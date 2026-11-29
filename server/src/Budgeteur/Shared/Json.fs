namespace Budgeteur.Shared.Json

/// <summary>The API's JSON contract and the HTTP helpers that read and write
/// it. Every request and response body, and the OpenAPI document, use
/// <see cref="Json.options"/>.</summary>
/// <remarks>
/// <para>
/// System.Text.Json serialises F# records, options, lists and (since .NET 11)
/// unions. The contract adjusts its defaults to the API's rules:
/// </para>
/// <list type="bullet">
/// <item>Record fields are camelCase; union case names are kept as declared,
/// so a fieldless case is its name, e.g. <c>"Credit"</c>. Names are
/// case-sensitive.</item>
/// <item>A field that is not an <c>option</c> is required and must not be
/// <c>null</c>; an <c>option</c> field may be <c>null</c> or missing. A union
/// case's fields are required.</item>
/// <item><c>decimal</c> and <c>int64</c> are JSON strings, so no JSON parser
/// converts them to floating point. Reading also accepts a number.</item>
/// </list>
/// </remarks>
module Json =
    open System
    open System.Globalization
    open System.Text.Encodings.Web
    open System.Text.Json
    open System.Text.Json.Serialization
    open System.Text.Json.Serialization.Metadata
    open System.Threading.Tasks

    open Microsoft.AspNetCore.Http
    open Microsoft.FSharp.Reflection

    open Budgeteur.Shared.DomainError

    type private DecimalConverter () =
        inherit JsonConverter<decimal> ()

        override _.Read (reader, _, _) =
            match reader.TokenType with
            | JsonTokenType.String ->
                match
                    Decimal.TryParse (
                        reader.GetString (),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture
                    )
                with
                | true, value -> value
                | false, _ -> raise (JsonException "Expected a decimal.")
            | _ -> reader.GetDecimal ()

        override _.Write (writer, value, _) =
            writer.WriteStringValue (
                value.ToString CultureInfo.InvariantCulture
            )

    type private Int64Converter () =
        inherit JsonConverter<int64> ()

        override _.Read (reader, _, _) =
            match reader.TokenType with
            | JsonTokenType.String ->
                match
                    Int64.TryParse (
                        reader.GetString (),
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture
                    )
                with
                | true, value -> value
                | false, _ -> raise (JsonException "Expected an integer.")
            | _ -> reader.GetInt64 ()

        override _.Write (writer, value, _) =
            writer.WriteStringValue (
                value.ToString CultureInfo.InvariantCulture
            )

    let private isOption (t : Type) =
        t.IsGenericType
        && (let definition = t.GetGenericTypeDefinition ()

            definition = typedefof<option<_>>
            || definition = typedefof<voption<_>>)

    /// Apply the field rules to a record's contract. F# emits no nullability
    /// annotations, so the contract states them.
    let private recordContract (typeInfo : JsonTypeInfo) =
        if
            typeInfo.Kind = JsonTypeInfoKind.Object
            && FSharpType.IsRecord typeInfo.Type
        then
            for property in typeInfo.Properties do
                property.Name <-
                    JsonNamingPolicy.CamelCase.ConvertName property.Name

                let isOptional = isOption property.PropertyType
                property.IsGetNullable <- isOptional
                property.IsSetNullable <- isOptional

                // The constructor sets record fields, but System.Text.Json
                // only marks a property required when it has a setter.
                if not isOptional && isNull property.Set then
                    property.Set <- Action<obj, obj>(fun _ _ -> ())

                // Set either way: requiring constructor parameters (see
                // configure) would otherwise require options too.
                property.IsRequired <- not isOptional

    /// <summary>Apply the contract to the options, e.g. ASP.NET Core's
    /// <c>JsonOptions</c>, which the OpenAPI document reads.</summary>
    let configure (options : JsonSerializerOptions) =
        // Like the encoder it replaced, escape only what JSON requires. The
        // default also escapes HTML-sensitive characters such as quotes,
        // which a JSON response does not need.
        options.Encoder <- JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        options.PropertyNamingPolicy <- null
        options.PropertyNameCaseInsensitive <- false
        options.NumberHandling <- JsonNumberHandling.Strict
        options.RespectNullableAnnotations <- true
        // So a union case's fields are required, e.g. the tag id of a tag
        // target.
        options.RespectRequiredConstructorParameters <- true
        options.Converters.Add (DecimalConverter ())
        options.Converters.Add (Int64Converter ())

        // An explicit resolver, because a trimmed publish disables the
        // reflection-based default.
        options.TypeInfoResolver <-
            DefaultJsonTypeInfoResolver().WithAddedModifier recordContract

    let options : JsonSerializerOptions =
        let options = JsonSerializerOptions ()
        configure options
        options.MakeReadOnly ()
        options

    let write (ctx : HttpContext) (value : 'T) =
        ctx.Response.WriteAsJsonAsync (value, options, ctx.RequestAborted)

    /// <summary>Read the request body, or fail with <c>ValidationFailed</c>
    /// naming the first problem, e.g. a missing field.</summary>
    let read<'T> (ctx : HttpContext) : Task<Result<'T, DomainError>> =
        task {
            try
                match!
                    JsonSerializer.DeserializeAsync<'T>(
                        ctx.Request.Body,
                        options,
                        ctx.RequestAborted
                    )
                with
                | value when isNull (box value) ->
                    return
                        Error (
                            ValidationFailed "Expected a JSON value, got null."
                        )
                | value -> return Ok value
            with :? JsonException as ex ->
                return Error (ValidationFailed ex.Message)
        }
