namespace Budgeteur.Tests

open System.Net.Http
open System.Text
open System.Text.Json
open Expecto

open Budgeteur.Domain.Tag
open Budgeteur.Domain.Term
open Budgeteur.Shared.Json

/// JSON helpers for driving the test HTTP client. Each builds a UTF-8 JSON body
/// from the given value and sends it with the corresponding HTTP method.
module TestHttp =

    let postJson (client : HttpClient) (url : string) (value : 'T) =
        let json = JsonSerializer.Serialize (value, Json.options)

        let content =
            new StringContent (json, Encoding.UTF8, "application/json")

        client.PostAsync (url, content)

    let putJson (client : HttpClient) (url : string) (value : 'T) =
        let json = JsonSerializer.Serialize (value, Json.options)

        let content =
            new StringContent (json, Encoding.UTF8, "application/json")

        client.PutAsync (url, content)

    let patchJson (client : HttpClient) (url : string) (value : 'T) =
        let json = JsonSerializer.Serialize (value, Json.options)

        let content =
            new StringContent (json, Encoding.UTF8, "application/json")

        client.PatchAsync (url, content)

    /// Send a QUERY: a read whose criteria are in the JSON body.
    let queryJson (client : HttpClient) (url : string) (value : 'T) =
        let json = JsonSerializer.Serialize (value, Json.options)

        let request =
            new HttpRequestMessage (
                HttpMethod.Query,
                url,
                Content =
                    new StringContent (json, Encoding.UTF8, "application/json")
            )

        client.SendAsync request

    /// Fill the Oxpecker routef `{%O:guid}` placeholder in an item path with a
    /// concrete id.
    let itemPath (path : string) (id : System.Guid) =
        path.Replace ("{%O:guid}", id.ToString ())

    /// Decode a JSON response body, failing the test with the decoder's message
    /// rather than an opaque null.
    let readJson<'T> (response : HttpResponseMessage) : Async<'T> =
        async {
            let! body = response.Content.ReadAsStringAsync () |> Async.AwaitTask

            try
                return JsonSerializer.Deserialize<'T>(body, Json.options)
            with :? JsonException as ex ->
                return failtest ex.Message
        }

/// Data that tests in several slices need to set up.
module Seed =
    open System
    open System.Net

    open Budgeteur.Feature.Account
    open Budgeteur.Feature.Tag
    open Budgeteur.Feature.Transaction

    /// Create a tag and return its server-assigned id.
    let tag
        (client : HttpClient)
        (name : string)
        (kind : TagKind)
        : Async<Guid> =
        async {
            let request : CreateTag.CreateTagRequest = {
                Name = name
                Color = TagColor.Green
                Kind = kind
            }

            let! response =
                TestHttp.postJson client CreateTag.Path request
                |> Async.AwaitTask

            Expect.equal
                response.StatusCode
                HttpStatusCode.Created
                "creating a tag should return 201"

            let! tag = TestHttp.readJson<TagResponse> response
            return tag.Id
        }

    /// Create a current account, with a balance when one is given, and return
    /// its server-assigned id.
    let account
        (client : HttpClient)
        (name : string)
        (balance : (DateOnly * decimal) option)
        : Async<Guid> =
        async {
            let request : CreateAccount.CreateAccountRequest = {
                Name = name
                Number = None
                Term = Term.Current
                Balance =
                    balance
                    |> Option.map (fun (asOf, balance) -> {
                        Balance = balance
                        AsOf = asOf
                    })
            }

            let! response =
                TestHttp.postJson client CreateAccount.Path request
                |> Async.AwaitTask

            Expect.equal
                response.StatusCode
                HttpStatusCode.Created
                "creating an account should return 201"

            let! account = TestHttp.readJson<AccountResponse> response
            return account.Id
        }

    /// Record a balance for the account as of the date.
    let balance
        (client : HttpClient)
        (accountId : Guid)
        (asOf : DateOnly)
        (balance : decimal)
        : Async<unit> =
        async {
            let request : BalanceEntryRequest = {
                Balance = balance
                AsOf = asOf
            }

            let! response =
                TestHttp.postJson
                    client
                    (TestHttp.itemPath RecordBalance.Path accountId)
                    request
                |> Async.AwaitTask

            Expect.equal
                response.StatusCode
                HttpStatusCode.OK
                "recording a balance should return 200"
        }

    /// Create an untagged transaction on the account.
    let transaction
        (client : HttpClient)
        (accountId : Guid)
        (date : DateOnly)
        (amount : decimal)
        : Async<unit> =
        async {
            let request : CreateTransaction.CreateTransactionRequest = {
                Amount = amount
                Description = "Seeded"
                Date = date
                IsTransfer = false
                TagId = None
                AccountId = Some accountId
            }

            let! response =
                TestHttp.postJson client CreateTransaction.Path request
                |> Async.AwaitTask

            Expect.equal
                response.StatusCode
                HttpStatusCode.Created
                "creating a transaction should return 201"
        }

/// Assertions for user scoping: every query must filter by the `sub` claim.
module Scoping =
    open System.Net
    open Expecto

    /// Assert that `otherUser` can neither read, list, replace, nor delete the
    /// item at `itemPath`, and that `owner` can still read it afterwards.
    let expectHiddenFrom
        (owner : HttpClient)
        (otherUser : HttpClient)
        (listPath : string)
        (itemPath : string)
        (replacement : 'T)
        =
        async {
            let! read = otherUser.GetAsync itemPath |> Async.AwaitTask

            Expect.equal
                read.StatusCode
                HttpStatusCode.NotFound
                "another user's read should be 404"

            let! list = otherUser.GetStringAsync listPath |> Async.AwaitTask
            Expect.equal list "[]" "another user's list should be empty"

            let! update =
                TestHttp.putJson otherUser itemPath replacement
                |> Async.AwaitTask

            Expect.equal
                update.StatusCode
                HttpStatusCode.NotFound
                "another user's update should be 404"

            let! delete = otherUser.DeleteAsync itemPath |> Async.AwaitTask

            Expect.equal
                delete.StatusCode
                HttpStatusCode.NotFound
                "another user's delete should be 404"

            let! stillThere = owner.GetAsync itemPath |> Async.AwaitTask

            Expect.equal
                stillThere.StatusCode
                HttpStatusCode.OK
                "the owner should still see the item"
        }
