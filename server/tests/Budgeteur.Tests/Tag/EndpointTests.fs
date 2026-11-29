namespace Budgeteur.Tests.Tag

module EndpointTests =
    open System.Net
    open System.Text.Json
    open System.Text.Json.Nodes
    open Expecto

    open Budgeteur.Domain.Tag
    open Budgeteur.Feature.Tag
    open Budgeteur.Shared.Json
    open Budgeteur.Tests

    let private createRequest
        (name : string)
        (kind : TagKind)
        : CreateTag.CreateTagRequest = {
        Name = name
        Color = TagColor.Green
        Kind = kind
    }

    let private updateRequest
        (name : string)
        (kind : TagKind)
        : UpdateTag.UpdateTagRequest = {
        Name = name
        Color = TagColor.Green
        Kind = kind
    }

    let private newApp () =
        TestApp.create (TestAppConfig.empty |> TestAppConfig.withTags)

    [<Tests>]
    let tests =
        testList "Tags" [
            testCaseAsync "the kind is stored on create and replaced on update"
            <| async {
                use app = newApp ()

                let! created =
                    TestHttp.postJson
                        app.Client
                        CreateTag.Path
                        (createRequest "Salary" TagKind.Income)
                    |> Async.AwaitTask

                Expect.equal
                    created.StatusCode
                    HttpStatusCode.Created
                    "create should return 201"

                let! created = TestHttp.readJson<TagResponse> created

                Expect.equal
                    created.Kind
                    TagKind.Income
                    "create should return the kind"

                let! updated =
                    TestHttp.putJson
                        app.Client
                        (TestHttp.itemPath UpdateTag.Path created.Id)
                        (updateRequest "Salary" TagKind.Expense)
                    |> Async.AwaitTask

                Expect.equal
                    updated.StatusCode
                    HttpStatusCode.OK
                    "update should return 200"

                let! read =
                    app.Client.GetAsync (
                        TestHttp.itemPath ReadTag.Path created.Id
                    )
                    |> Async.AwaitTask

                let! read = TestHttp.readJson<TagResponse> read

                Expect.equal
                    read.Kind
                    TagKind.Expense
                    "the stored kind should be the updated one"
            }

            testCaseAsync "a tag is scoped to the owning user"
            <| async {
                use app = newApp ()
                use otherUser = app.ClientForUser "other-user"

                let! id = Seed.tag app.Client "Salary" TagKind.Income

                do!
                    Scoping.expectHiddenFrom
                        app.Client
                        otherUser
                        ReadAllTags.Path
                        (TestHttp.itemPath ReadTag.Path id)
                        (updateRequest "Hijacked" TagKind.Expense)
            }

            testCaseAsync "an unknown kind is reported as a bad request"
            <| async {
                use app = newApp ()

                let body =
                    JsonSerializer.SerializeToNode (
                        createRequest "Transfers" TagKind.Expense,
                        Json.options
                    )

                body["kind"] <- JsonValue.Create "Transfer"

                let! response =
                    TestHttp.postJson app.Client CreateTag.Path body
                    |> Async.AwaitTask

                Expect.equal
                    response.StatusCode
                    HttpStatusCode.BadRequest
                    "an unknown kind should be rejected"

                let! tags =
                    app.Client.GetAsync ReadAllTags.Path |> Async.AwaitTask

                let! tags = TestHttp.readJson<TagResponse list> tags
                Expect.isEmpty tags "a rejected tag should not be stored"
            }

            testCaseAsync "an unknown colour is reported as a bad request"
            <| async {
                use app = newApp ()

                let body =
                    JsonSerializer.SerializeToNode (
                        createRequest "Groceries" TagKind.Expense,
                        Json.options
                    )

                body["color"] <- JsonValue.Create "#22C55E"

                let! response =
                    TestHttp.postJson app.Client CreateTag.Path body
                    |> Async.AwaitTask

                Expect.equal
                    response.StatusCode
                    HttpStatusCode.BadRequest
                    "a hex colour should be rejected"
            }
        ]
