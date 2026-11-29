namespace Budgeteur.Shared.OpenApi

open System

/// <summary>
/// Declarative hints describing how a refined or constrained value is
/// represented on the wire. A hint is applied to an OpenAPI schema by
/// <see cref="OpenApi.SchemaHintTransformer"/>; the annotated field stays a
/// primitive, so decoding is unaffected.
/// </summary>
/// <remarks>
/// <para>
/// Prefer the native <c>System.ComponentModel.DataAnnotations</c> attributes
/// wherever they express the constraint: ASP.NET Core maps them onto JSON
/// Schema keywords for free. Avoid <c>[&lt;Required&gt;]</c> on F# records:
/// the JSON contract already requires every field that is not an option (see
/// <see cref="OpenApi.RequiredSchemaTransformer"/>).
/// </para>
/// <para>
/// Use <see cref="SchemaHint.EnumAttribute"/> to document a string enum derived
/// from an F# union's cases, and <see cref="SchemaHint.DecimalAttribute"/> to
/// mark a decimal as a non-negative money value. Hints document only; they do
/// not validate, so keep them in step with the domain invariants.
/// </para>
/// <para>
/// See <c>docs/openapi.md</c> for the native attribute reference, the full
/// guidance, and future migrations (e.g. the F# union transformer in
/// Oxpecker.OpenApi PR #98) and alternatives.
/// </para>
/// </remarks>
module SchemaHint =
    /// <summary>
    /// Documents a string property as an enum, deriving the accepted values
    /// from the cases of an F# discriminated union, e.g.
    /// <c>SchemaHint.Enum(typeof&lt;Side&gt;)</c>.
    /// </summary>
    /// <remarks>
    /// The emitted values are the union case names, so they must match the wire
    /// strings. They do for the domain enums, whose <c>toString</c> returns the
    /// case names. If a case name ever diverges from its wire value, either
    /// reflect a dedicated union whose names match or fall back to
    /// <c>[&lt;RegularExpression&gt;]</c>.
    /// </remarks>
    [<AttributeUsage(AttributeTargets.Class
                     ||| AttributeTargets.Struct
                     ||| AttributeTargets.Property
                     ||| AttributeTargets.Field)>]
    type EnumAttribute (unionType : Type) =
        inherit Attribute ()

        member _.UnionType = unionType

    /// <summary>
    /// Marks a decimal property as a non-negative money value, e.g.
    /// <c>SchemaHint.Decimal (NonNegative = true)</c>.
    /// </summary>
    /// <remarks>
    /// Decimals are encoded as JSON strings, so the published decimal schema is
    /// a <c>string</c> with a money pattern (see
    /// <see cref="OpenApi.StringNumberSchemaTransformer"/>). The pattern is
    /// signed by default; set <c>NonNegative</c> to drop the sign, mirroring
    /// the domain rule that a magnitude cannot be negative.
    /// </remarks>
    [<AttributeUsage(AttributeTargets.Class
                     ||| AttributeTargets.Struct
                     ||| AttributeTargets.Property
                     ||| AttributeTargets.Field)>]
    type DecimalAttribute () =
        inherit Attribute ()

        member val NonNegative = false with get, set

module OpenApi =
    open Microsoft.AspNetCore.Builder
    open Microsoft.AspNetCore.OpenApi
    open Microsoft.Extensions.DependencyInjection
    open Microsoft.FSharp.Reflection
    open Microsoft.OpenApi
    open Oxpecker.OpenApi
    open Scalar.AspNetCore
    open System.Collections.Concurrent
    open System.Collections.Generic
    open System.IO
    open System.Reflection
    open System.Text.Json
    open System.Text.Json.Nodes
    open System.Text.Json.Serialization.Metadata
    open System.Threading
    open System.Threading.Tasks
    open System.Xml.Linq

    open Budgeteur.Shared.Auth
    open Budgeteur.Shared.Config
    open Budgeteur.Shared.Json

    /// <summary>
    /// Lists the properties the JSON contract requires. The schema exporter
    /// treats every constructor parameter as required, including a record's
    /// <c>option</c> fields, which the contract lets a request leave out.
    /// </summary>
    type RequiredSchemaTransformer () =
        interface IOpenApiSchemaTransformer with
            member _.TransformAsync
                (schema, context, _cancellationToken : CancellationToken)
                =
                if context.JsonTypeInfo.Kind = JsonTypeInfoKind.Object then
                    schema.Required <-
                        context.JsonTypeInfo.Properties
                        |> Seq.filter _.IsRequired
                        |> Seq.map _.Name
                        |> HashSet<string>

                Task.CompletedTask

    /// <summary>
    /// Populates schema and property descriptions from F# XML doc comments
    /// (`summary` tags on types and record fields).
    /// </summary>
    type XmlDocSchemaTransformer () =
        let loadedDocs = ConcurrentDictionary<string, Map<string, string>>()

        let tryLoadDoc (asm : Assembly) : Map<string, string> =
            let xmlPath = Path.ChangeExtension (asm.Location, ".xml")

            if File.Exists xmlPath then
                let doc = XDocument.Load xmlPath

                doc.Descendants (XName.Get "member")
                |> Seq.choose (fun el ->
                    let name = el.Attribute (XName.Get "name") |> Option.ofObj

                    let summary =
                        el.Element (XName.Get "summary")
                        |> Option.ofObj
                        |> Option.map (fun e -> e.Value.Trim ())

                    match name, summary with
                    | Some n, Some s -> Some (n.Value, s)
                    | _ -> None)
                |> Map.ofSeq
            else
                Map.empty

        let getSummaries (asm : Assembly) : Map<string, string> =
            loadedDocs.GetOrAdd (asm.Location, fun _ -> tryLoadDoc asm)

        /// A property whose type is a component, such as a union, becomes a
        /// reference to it; ASP.NET Core writes this metadata as the
        /// reference's description.
        let describe (property : IOpenApiSchema) (summary : string) =
            match property with
            | :? OpenApiSchema as property ->
                property.Description <- summary

                if isNull property.Metadata then
                    property.Metadata <- Dictionary<string, obj>()

                property.Metadata["x-ref-description"] <- summary
            | _ -> ()

        interface IOpenApiSchemaTransformer with
            member _.TransformAsync
                (schema, context, _cancellationToken : CancellationToken)
                =
                let jsonType = context.JsonTypeInfo.Type
                // .NET reflection uses '+' for nested types but XML doc uses
                // '.'
                let xmlTypeName = jsonType.FullName.Replace ('+', '.')

                let summaries = getSummaries jsonType.Assembly

                // Set type-level description from <summary> on the type itself
                let typeKey = $"T:%s{xmlTypeName}"

                match summaries.TryFind typeKey with
                | Some summary -> schema.Description <- summary
                | None -> ()

                // Set property descriptions from <summary> on record fields,
                // under the names the JSON contract gives them
                if context.JsonTypeInfo.Kind = JsonTypeInfoKind.Object then
                    for property in context.JsonTypeInfo.Properties do
                        match property.AttributeProvider with
                        | :? MemberInfo as field ->
                            let fieldKey = $"P:%s{xmlTypeName}.%s{field.Name}"

                            match summaries.TryFind fieldKey with
                            | Some summary when
                                not (isNull schema.Properties)
                                && schema.Properties.ContainsKey property.Name
                                ->
                                describe
                                    schema.Properties[property.Name]
                                    summary
                            | _ -> ()
                        | _ -> ()

                Task.CompletedTask

    /// <summary>
    /// Applies <see cref="SchemaHint"/> attributes to generated schemas, so
    /// refined values are documented as their wire representation: an enum
    /// derived from a union's cases.
    /// </summary>
    type SchemaHintTransformer () =
        interface IOpenApiSchemaTransformer with
            member _.TransformAsync
                (schema, context, _cancellationToken : CancellationToken)
                =
                let apply (provider : ICustomAttributeProvider) =
                    for attribute in
                        provider.GetCustomAttributes (
                            typeof<SchemaHint.EnumAttribute>,
                            false
                        ) do
                        let hint = attribute :?> SchemaHint.EnumAttribute

                        schema.Type <- Nullable JsonSchemaType.String

                        schema.Enum <-
                            ResizeArray<JsonNode> [
                                for case in
                                    FSharpType.GetUnionCases hint.UnionType ->
                                    JsonValue.Create case.Name :> JsonNode
                            ]

                if not (isNull context.JsonPropertyInfo) then
                    apply context.JsonPropertyInfo.AttributeProvider

                apply context.JsonTypeInfo.Type

                Task.CompletedTask

    /// <summary>
    /// Documents the numbers the JSON contract (<c>Shared/Json.fs</c>) encodes
    /// as strings. A <c>decimal</c> uses the money pattern, which allows at
    /// most two fraction digits, matching the domain's rounding to cents; a
    /// property marked with
    /// <see cref="SchemaHint.DecimalAttribute.NonNegative"/> uses the unsigned
    /// pattern. An <c>int64</c> uses an integer pattern.
    /// </summary>
    type StringNumberSchemaTransformer () =
        let signedPattern = @"^-?(?:0|[1-9]\d*)(?:\.\d{1,2})?$"
        let nonNegativePattern = @"^(?:0|[1-9]\d*)(?:\.\d{1,2})?$"
        let integerPattern = @"^-?(?:0|[1-9]\d*)$"

        interface IOpenApiSchemaTransformer with
            member _.TransformAsync
                (schema, context, _cancellationToken : CancellationToken)
                =
                if context.JsonTypeInfo.Type = typeof<decimal> then
                    schema.Type <- Nullable JsonSchemaType.String
                    schema.Format <- null
                    schema.Minimum <- null
                    schema.Maximum <- null
                    schema.MultipleOf <- Nullable ()

                    let isNonNegative =
                        not (isNull context.JsonPropertyInfo)
                        && context.JsonPropertyInfo
                            .AttributeProvider.GetCustomAttributes (
                                typeof<SchemaHint.DecimalAttribute>,
                                false
                            )
                           |> Array.exists (fun attribute ->
                               (attribute :?> SchemaHint.DecimalAttribute)
                                   .NonNegative)

                    schema.Pattern <-
                        if isNonNegative then
                            nonNegativePattern
                        else
                            signedPattern
                elif context.JsonTypeInfo.Type = typeof<int64> then
                    schema.Type <- Nullable JsonSchemaType.String
                    schema.Format <- null
                    schema.Pattern <- integerPattern

                Task.CompletedTask

    /// <summary>Register the OpenAPI document: the schema transformers above,
    /// and the security schemes the Scalar docs use to obtain a
    /// token.</summary>
    let configureServices
        (services : IServiceCollection)
        (oauth2 : OAuth2Config)
        =
        let oauth2AuthUrl = oauth2.AuthorizationUrl
        let oauth2TokenUrl = oauth2.TokenUrl

        // The document describes the JSON contract the endpoints use.
        services.ConfigureHttpJsonOptions (fun options ->
            Json.configure options.SerializerOptions)
        |> ignore

        services.AddOpenApi (fun options ->
            options.AddSchemaTransformer<FSharpOptionSchemaTransformer>()
            |> ignore

            options.AddSchemaTransformer<FSharpUnionSchemaTransformer>()
            |> ignore

            options.AddSchemaTransformer<RequiredSchemaTransformer>() |> ignore
            options.AddSchemaTransformer<XmlDocSchemaTransformer>() |> ignore
            options.AddSchemaTransformer<SchemaHintTransformer>() |> ignore

            options.AddSchemaTransformer<StringNumberSchemaTransformer>()
            |> ignore

            options.AddDocumentTransformer (fun doc _ _ ->
                if isNull doc.Components then
                    doc.Components <- OpenApiComponents ()

                if isNull doc.Components.SecuritySchemes then
                    doc.Components.SecuritySchemes <-
                        Dictionary<string, IOpenApiSecurityScheme>()

                doc.Components.SecuritySchemes["bearerAuth"] <-
                    OpenApiSecurityScheme (
                        Type = SecuritySchemeType.Http,
                        Scheme = "bearer",
                        BearerFormat = "JWT",
                        Description =
                            "JWT access token from Authelia. Use the Scalar \
                            OAuth2 flow to obtain one."
                    )

                doc.Components.SecuritySchemes["scalarOAuth2"] <-
                    OpenApiSecurityScheme (
                        Type = SecuritySchemeType.OAuth2,
                        Flows =
                            OpenApiOAuthFlows (
                                AuthorizationCode =
                                    OpenApiOAuthFlow (
                                        AuthorizationUrl = Uri oauth2AuthUrl,
                                        TokenUrl = Uri oauth2TokenUrl
                                    )
                            )
                    )

                Task.CompletedTask)
            |> ignore

            // Per operation, so endpoints outside Auth.authenticated (status)
            // are documented as open.
            options.AddOperationTransformer (fun operation context _ ->
                let requiresAuthentication =
                    context.Description.ActionDescriptor.EndpointMetadata
                    |> Seq.exists (fun metadata ->
                        metadata :? Auth.RequiresAuthentication)

                if requiresAuthentication then
                    operation.Security <-
                        ResizeArray [ Auth.oauthRequirement context.Document ]

                Task.CompletedTask)
            |> ignore)
        |> ignore

    /// <summary>Serve the OpenAPI document and the Scalar API
    /// reference.</summary>
    let mapEndpoints (app : WebApplication) (clientId : string) =
        app.MapOpenApi () |> ignore

        app.MapScalarApiReference (fun opts ->
            opts
                .WithTitle("Budgeteur API")
                .WithTheme(ScalarTheme.DeepSpace)
                .WithDefaultHttpClient(ScalarTarget.Http, ScalarClient.Curl)
            |> ignore

            opts
                .AddPreferredSecuritySchemes([| "scalarOAuth2" |])
                .AddAuthorizationCodeFlow(
                    "scalarOAuth2",
                    fun flow ->
                        flow.ClientId <- clientId
                        flow.Pkce <- Pkce.Sha256

                        flow.SelectedScopes <- [|
                            "openid"
                            "profile"
                            "email"
                        |]
                )
            |> ignore)
        |> ignore
