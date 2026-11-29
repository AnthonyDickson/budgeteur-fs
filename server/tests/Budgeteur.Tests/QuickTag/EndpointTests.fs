namespace Budgeteur.Tests.QuickTag

module EndpointTests =
    open System
    open System.Net
    open System.Net.Http
    open System.Text.Json.Nodes
    open Expecto
    open Microsoft.Data.Sqlite

    open Budgeteur.Domain.Categorisation
    open Budgeteur.Domain.Rule
    open Budgeteur.Domain.Tag
    open Budgeteur.Feature.AutoTag
    open Budgeteur.Feature.QuickTag
    open Budgeteur.Feature.Rule
    open Budgeteur.Feature.Transaction
    open Budgeteur.Tests

    let private newApp () =
        TestApp.create (
            TestAppConfig.empty
            |> TestAppConfig.withQuickTag
            |> TestAppConfig.withAutoTag
            |> TestAppConfig.withRules
            |> TestAppConfig.withTags
            |> TestAppConfig.withTransactions
        )

    let private createRuleWith (client : HttpClient) pattern target =
        async {
            let request : CreateRule.CreateRuleRequest = {
                Pattern = pattern
                Target = target
            }

            let! response =
                TestHttp.postJson client CreateRule.Path request
                |> Async.AwaitTask

            Expect.equal
                response.StatusCode
                HttpStatusCode.Created
                "creating a rule should return 201"

            return! TestHttp.readJson<RuleResponse> response
        }

    let private createRule (client : HttpClient) pattern tagId =
        async {
            let! _ = createRuleWith client pattern (RuleTarget.Tag tagId)
            ()
        }

    let private createTransferRule (client : HttpClient) pattern =
        createRuleWith client pattern RuleTarget.Transfer

    let private untagged
        description
        : CreateTransaction.CreateTransactionRequest = {
        Amount = -42.50m
        Description = description
        Date = DateOnly (2026, 10, 1)
        IsTransfer = false
        TagId = None
        AccountId = None
    }

    let private create
        (client : HttpClient)
        (request : CreateTransaction.CreateTransactionRequest)
        =
        async {
            let! response =
                TestHttp.postJson client CreateTransaction.Path request
                |> Async.AwaitTask

            let! created = TestHttp.readJson<TransactionResponse> response
            return created.Id
        }

    let private quickTagWith
        (suggested : bool)
        (client : HttpClient)
        (id : Guid)
        (tagId : Guid)
        =
        TestHttp.putJson
            client
            (TestHttp.itemPath QuickTagTransaction.Path id)
            ({ TagId = tagId; Suggested = suggested }
            : QuickTagTransaction.QuickTagRequest)
        |> Async.AwaitTask

    let private quickTag = quickTagWith false

    let private dismiss (client : HttpClient) (id : Guid) =
        client.DeleteAsync (TestHttp.itemPath DismissTransaction.Path id)
        |> Async.AwaitTask

    let private markTransferWith
        (suggested : bool)
        (client : HttpClient)
        (id : Guid)
        =
        TestHttp.putJson
            client
            (TestHttp.itemPath MarkTransfer.Path id)
            ({ Suggested = suggested } : MarkTransfer.MarkTransferRequest)
        |> Async.AwaitTask

    let private markTransfer = markTransferWith false

    let private approve
        (client : HttpClient)
        (target : RuleTarget)
        (transactionIds : Guid list)
        =
        TestHttp.postJson client ApproveSuggestion.Path {
            Target = target
            TransactionIds = transactionIds
        }
        |> Async.AwaitTask

    /// <summary>The stored source of the transaction's categorisation. A
    /// transfer's source is not in any response.</summary>
    let private readSource (app : TestApp) (id : Guid) =
        use conn = new SqliteConnection (app.ConnectionString)
        conn.Open ()
        use cmd = conn.CreateCommand ()

        cmd.CommandText <-
            "SELECT Kind, Source FROM Categorisations WHERE TransactionId = $id"

        cmd.Parameters.AddWithValue ("$id", id) |> ignore
        use reader = cmd.ExecuteReader ()

        if reader.Read () then
            Some (reader.GetString 0, reader.GetString 1)
        else
            None

    let private expectStatus
        (expected : HttpStatusCode)
        (message : string)
        (response : HttpResponseMessage)
        =
        Expect.equal response.StatusCode expected message

    let private readTag (client : HttpClient) (id : Guid) =
        async {
            let! response =
                client.GetAsync (TestHttp.itemPath ReadTransaction.Path id)
                |> Async.AwaitTask

            let! transaction = TestHttp.readJson<TransactionResponse> response
            return transaction.Tag
        }

    let private readQueue (client : HttpClient) =
        async {
            let! response =
                TestHttp.queryJson client ReadQueue.Path { Target = None }
                |> Async.AwaitTask

            Expect.equal
                response.StatusCode
                HttpStatusCode.OK
                "reading the queue should return 200"

            return! TestHttp.readJson<QueueResponse> response
        }

    let private onDate description (date : DateOnly) = {
        untagged description with
            Date = date
    }

    /// <summary>How many transactions "Tag untagged" tags. A dismissed
    /// transaction has no tag but is not untagged, so a run skips it.</summary>
    let private tagUntagged (client : HttpClient) =
        async {
            let! response =
                TestHttp.postJson client RunAutoTag.Path {
                    Action = AutoTagAction.TagUntagged
                }
                |> Async.AwaitTask

            let! counts = TestHttp.readJson<RunAutoTagResponse> response
            return counts.Tagged
        }

    [<Tests>]
    let tests =
        testList "QuickTag" [
            testCaseAsync
                "quick tagging sets a manual tag, replacing a dismissal"
            <| async {
                use app = newApp ()
                let! groceries = Seed.tag app.Client "Groceries" TagKind.Expense
                let! id = create app.Client (untagged "Countdown")

                let! response = quickTag app.Client id groceries
                expectStatus HttpStatusCode.NoContent "tagging is 204" response

                let! response = quickTag app.Client id groceries

                expectStatus
                    HttpStatusCode.NoContent
                    "repeating is 204"
                    response

                let! tag = readTag app.Client id

                Expect.equal
                    tag
                    (Some {
                        Id = groceries
                        Source = Source.Manual
                    })
                    "the tag should be manual"

                let! response = dismiss app.Client id

                expectStatus
                    HttpStatusCode.NoContent
                    "dismissing is 204"
                    response

                let! tag = readTag app.Client id
                Expect.isNone tag "a dismissed transaction has no tag"

                let! _ = quickTag app.Client id groceries
                let! tag = readTag app.Client id

                Expect.equal
                    tag
                    (Some {
                        Id = groceries
                        Source = Source.Manual
                    })
                    "a tag should replace the dismissal"
            }

            testCaseAsync "rules never tag a dismissed transaction"
            <| async {
                use app = newApp ()
                let! groceries = Seed.tag app.Client "Groceries" TagKind.Expense
                do! createRule app.Client "COUNTDOWN" groceries
                let! id = create app.Client (untagged "Countdown")

                let! response = dismiss app.Client id

                expectStatus
                    HttpStatusCode.NoContent
                    "dismissing is 204"
                    response

                let! response = dismiss app.Client id

                expectStatus
                    HttpStatusCode.NoContent
                    "repeating is 204"
                    response

                let! tagged = tagUntagged app.Client
                Expect.equal tagged 0 "tag untagged should skip the dismissal"
                let! tag = readTag app.Client id
                Expect.isNone tag "the transaction should stay without a tag"
            }

            testCaseAsync "another user's transaction is not found"
            <| async {
                use app = newApp ()
                let! groceries = Seed.tag app.Client "Groceries" TagKind.Expense
                do! createRule app.Client "COUNTDOWN" groceries
                let! id = create app.Client (untagged "Countdown")

                let other = app.ClientForUser "other-user"
                let! otherTag = Seed.tag other "Dining" TagKind.Expense

                let! response = quickTag other id otherTag
                expectStatus HttpStatusCode.NotFound "tagging is 404" response

                let! response = dismiss other id

                expectStatus
                    HttpStatusCode.NotFound
                    "dismissing is 404"
                    response

                let! response = markTransfer other id

                expectStatus
                    HttpStatusCode.NotFound
                    "a transfer is 404"
                    response

                let! tagged = tagUntagged app.Client
                Expect.equal tagged 1 "the transaction should still be untagged"
            }

            testCaseAsync "a tag the user does not have is rejected"
            <| async {
                use app = newApp ()
                let! id = create app.Client (untagged "Countdown")

                let other = app.ClientForUser "other-user"
                let! otherTag = Seed.tag other "Dining" TagKind.Expense

                let! response = quickTag app.Client id otherTag
                expectStatus HttpStatusCode.BadRequest "another user's" response

                let! response = quickTag app.Client id (Guid.CreateVersion7 ())
                expectStatus HttpStatusCode.BadRequest "missing" response

                let! tag = readTag app.Client id
                Expect.isNone tag "the transaction should stay untagged"
            }

            testCaseAsync "quick tagging a transfer replaces it"
            <| async {
                use app = newApp ()
                let! groceries = Seed.tag app.Client "Groceries" TagKind.Expense

                let! id =
                    create app.Client {
                        untagged "Countdown" with
                            IsTransfer = true
                    }

                let! response = quickTag app.Client id groceries
                expectStatus HttpStatusCode.NoContent "tagging is 204" response

                let! response =
                    app.Client.GetAsync (
                        TestHttp.itemPath ReadTransaction.Path id
                    )
                    |> Async.AwaitTask

                let! transaction =
                    TestHttp.readJson<TransactionResponse> response

                Expect.isFalse
                    transaction.IsTransfer
                    "the transaction should no longer be a transfer"

                Expect.equal
                    transaction.Tag
                    (Some {
                        Id = groceries
                        Source = Source.Manual
                    })
                    "the tag should be manual"
            }

            testCaseAsync
                "marking a transfer takes a transaction out of the queue"
            <| async {
                use app = newApp ()
                let! groceries = Seed.tag app.Client "Groceries" TagKind.Expense

                let! id =
                    create app.Client {
                        untagged "To savings" with
                            TagId = Some groceries
                    }

                let! response = markTransfer app.Client id
                expectStatus HttpStatusCode.NoContent "marking is 204" response

                let! response = markTransfer app.Client id

                expectStatus
                    HttpStatusCode.NoContent
                    "repeating is 204"
                    response

                let! response =
                    app.Client.GetAsync (
                        TestHttp.itemPath ReadTransaction.Path id
                    )
                    |> Async.AwaitTask

                let! transaction =
                    TestHttp.readJson<TransactionResponse> response

                Expect.isTrue transaction.IsTransfer "it should be a transfer"
                Expect.isNone transaction.Tag "the tag should be replaced"

                let! _ = dismiss app.Client id
                let! queue = readQueue app.Client
                Expect.isEmpty queue.Transactions "a dismissal leaves the queue"

                let! _ = markTransfer app.Client id
                let! queue = readQueue app.Client
                Expect.equal queue.Total 0 "a transfer is not in the queue"
            }

            testCaseAsync
                "the queue is the user's untagged transactions, newest first"
            <| async {
                use app = newApp ()
                let! groceries = Seed.tag app.Client "Groceries" TagKind.Expense

                let! older =
                    create app.Client (onDate "Older" (DateOnly (2026, 9, 1)))

                let! newer =
                    create app.Client (onDate "Newer" (DateOnly (2026, 10, 2)))
                // Same date as the next: the later id comes first.
                let! first =
                    create app.Client (onDate "First" (DateOnly (2026, 10, 1)))

                let! second =
                    create app.Client (onDate "Second" (DateOnly (2026, 10, 1)))

                let! _ =
                    create app.Client {
                        untagged "Tagged" with
                            TagId = Some groceries
                    }

                let! dismissed = create app.Client (untagged "Dismissed")
                let! _ = dismiss app.Client dismissed

                let! _ =
                    create app.Client {
                        untagged "Transfer" with
                            IsTransfer = true
                    }

                let other = app.ClientForUser "other-user"
                let! _ = create other (untagged "Another user's")

                let! queue = readQueue app.Client

                Expect.equal
                    (queue.Transactions |> List.map _.Id)
                    [ newer; second; first; older ]
                    "only untagged transactions, newest first"

                Expect.equal queue.Total 4 "the total should count the queue"

                Expect.equal
                    (List.tryHead queue.Transactions)
                    (Some {
                        Id = newer
                        Amount = -42.50m
                        Description = "Newer"
                        Date = DateOnly (2026, 10, 2)
                        AccountName = None
                        Suggestion = None
                    })
                    "an entry should carry the transaction's details"
            }

            testCaseAsync
                "a batch holds 50, and the next fetch continues the queue"
            <| async {
                use app = newApp ()

                let! ids =
                    [ 1..51 ]
                    |> List.map (fun day ->
                        create
                            app.Client
                            (onDate
                                $"Transaction {day}"
                                (DateOnly(2026, 1, 1).AddDays day)))
                    |> Async.Sequential

                let! queue = readQueue app.Client
                Expect.hasLength queue.Transactions 50 "a batch holds 50"
                Expect.equal queue.Total 51 "the total counts all 51"

                let oldest = ids[0]

                Expect.isFalse
                    (queue.Transactions |> List.exists (fun t -> t.Id = oldest))
                    "the oldest should wait for the next batch"

                for t in queue.Transactions do
                    let! _ = dismiss app.Client t.Id
                    ()

                let! queue = readQueue app.Client

                Expect.equal
                    (queue.Transactions |> List.map _.Id)
                    [ oldest ]
                    "the next batch should hold the rest"

                Expect.equal queue.Total 1 "the total should shrink"
            }

            testCaseAsync
                "the queue suggests from the current rules, counts, and filters"
            <| async {
                use app = newApp ()
                let! groceries = Seed.tag app.Client "Groceries" TagKind.Expense
                do! createRule app.Client "COUNTDOWN" groceries
                let! savings = createTransferRule app.Client "TO SAVINGS"
                let! _ = createTransferRule app.Client "ASB CARD"
                let! _ = create app.Client (untagged "Transfer to savings")
                let! _ = create app.Client (untagged "ASB CARD 1234")
                let! _ = create app.Client (untagged "Countdown")
                let! _ = create app.Client (untagged "Rent")

                let! queue = readQueue app.Client

                Expect.equal
                    (queue.Transactions
                     |> List.map (fun t ->
                         t.Description, t.Suggestion |> Option.map _.Pattern))
                    [
                        "Rent", None
                        "Countdown", Some "COUNTDOWN"
                        "ASB CARD 1234", Some "ASB CARD"
                        "Transfer to savings", Some "TO SAVINGS"
                    ]
                    "each row carries its winning rule's pattern"

                Expect.equal
                    queue.Suggestions
                    [
                        {
                            Target = RuleTarget.Tag groceries
                            Count = 1
                        }
                        {
                            Target = RuleTarget.Transfer
                            Count = 2
                        }
                    ]
                    "both transfer rules' suggestions are counted together"

                let! response =
                    TestHttp.queryJson app.Client ReadQueue.Path {
                        Target = Some RuleTarget.Transfer
                    }
                    |> Async.AwaitTask

                let! filtered = TestHttp.readJson<QueueResponse> response

                Expect.equal
                    (filtered.Transactions |> List.map _.Description)
                    [ "ASB CARD 1234"; "Transfer to savings" ]
                    "the filter keeps the rows suggested a transfer"

                Expect.equal filtered.Total 2 "the filtered total"

                // Editing a rule changes its suggestions without a run.
                let! _ =
                    TestHttp.putJson
                        app.Client
                        (TestHttp.itemPath UpdateRule.Path savings.Id)
                        ({
                            Pattern = "TO SAVINGS"
                            Target = RuleTarget.Tag groceries
                        }
                        : UpdateRule.UpdateRuleRequest)
                    |> Async.AwaitTask

                let! queue = readQueue app.Client

                Expect.equal
                    (queue.Transactions
                     |> List.tryFind (fun t ->
                         t.Description = "Transfer to savings")
                     |> Option.bind _.Suggestion)
                    (Some {
                        Target = RuleTarget.Tag groceries
                        Pattern = "TO SAVINGS"
                    })
                    "the edited rule's new target should be suggested"
            }

            testCaseAsync "the queue filter's target must be complete and known"
            <| async {
                use app = newApp ()

                for target in
                    [
                        """{"$type":"Tag"}"""
                        """{"$type":"Tag","tagId":"not-a-guid"}"""
                        "\"Dismissed\""
                    ] do
                    let! response =
                        TestHttp.queryJson
                            app.Client
                            ReadQueue.Path
                            (JsonNode.Parse $"""{{"target":{target}}}""")
                        |> Async.AwaitTask

                    expectStatus
                        HttpStatusCode.BadRequest
                        $"the target {target} should be rejected"
                        response
            }

            testCaseAsync "a choice flagged as the suggestion is accepted"
            <| async {
                use app = newApp ()
                let! groceries = Seed.tag app.Client "Groceries" TagKind.Expense
                let! tagged = create app.Client (untagged "Countdown")
                let! transfer = create app.Client (untagged "To savings")

                let! _ = quickTagWith true app.Client tagged groceries
                let! _ = markTransferWith true app.Client transfer

                Expect.equal
                    (readSource app tagged)
                    (Some ("Tagged", "Accepted"))
                    "the suggested tag is accepted"

                Expect.equal
                    (readSource app transfer)
                    (Some ("Transfer", "Accepted"))
                    "the suggested transfer is accepted"

                let! _ = quickTag app.Client tagged groceries
                let! _ = markTransfer app.Client transfer

                Expect.equal
                    (readSource app tagged)
                    (Some ("Tagged", "Manual"))
                    "a tag that was not the suggestion is manual"

                Expect.equal
                    (readSource app transfer)
                    (Some ("Transfer", "Manual"))
                    "a transfer that was not the suggestion is manual"
            }

            testCaseAsync "marking a transfer needs the suggestion flag"
            <| async {
                use app = newApp ()
                let! id = create app.Client (untagged "To savings")

                let! response =
                    app.Client.PutAsync (
                        TestHttp.itemPath MarkTransfer.Path id,
                        null
                    )
                    |> Async.AwaitTask

                expectStatus HttpStatusCode.BadRequest "no body is 400" response
                Expect.isNone (readSource app id) "nothing should be written"
            }

            testCaseAsync
                "approval accepts the listed transactions still queued"
            <| async {
                use app = newApp ()
                let! groceries = Seed.tag app.Client "Groceries" TagKind.Expense
                let! first = create app.Client (untagged "To savings 1")
                let! second = create app.Client (untagged "To savings 2")
                let! tagged = create app.Client (untagged "To savings 3")
                let! unlisted = create app.Client (untagged "To savings 4")
                // Tagged in another tab since the queue was read.
                let! _ = quickTag app.Client tagged groceries

                let! response =
                    approve app.Client RuleTarget.Transfer [
                        first
                        second
                        tagged
                    ]

                expectStatus HttpStatusCode.OK "approving is 200" response
                let! approval = TestHttp.readJson<ApprovalResponse> response
                Expect.equal approval.Changed 2 "only queued ones change"

                for id in [ first; second ] do
                    Expect.equal
                        (readSource app id)
                        (Some ("Transfer", "Accepted"))
                        "an approved transfer is accepted"

                Expect.equal
                    (readSource app tagged)
                    (Some ("Tagged", "Manual"))
                    "a transaction no longer queued is skipped"

                Expect.isNone (readSource app unlisted) "unlisted stays queued"

                let! response =
                    approve app.Client (RuleTarget.Tag groceries) [ unlisted ]

                let! approval = TestHttp.readJson<ApprovalResponse> response
                Expect.equal approval.Changed 1 "a tag can be approved too"

                Expect.equal
                    (readSource app unlisted)
                    (Some ("Tagged", "Accepted"))
                    "an approved tag is accepted"

                let! response = approve app.Client RuleTarget.Transfer []
                let! approval = TestHttp.readJson<ApprovalResponse> response
                Expect.equal approval.Changed 0 "an empty list changes nothing"
            }

            testCaseAsync "approval rejects ids and tags the user does not have"
            <| async {
                use app = newApp ()
                let! id = create app.Client (untagged "To savings")
                let other = app.ClientForUser "other-user"
                let! otherId = create other (untagged "Another user's")
                let! otherTag = Seed.tag other "Dining" TagKind.Expense

                let! response =
                    approve app.Client RuleTarget.Transfer [ id; otherId ]

                expectStatus
                    HttpStatusCode.NotFound
                    "another user's id is 404"
                    response

                Expect.isNone
                    (readSource app id)
                    "nothing should be written when one id is not found"

                let! response =
                    approve app.Client (RuleTarget.Tag otherTag) [ id ]

                expectStatus
                    HttpStatusCode.BadRequest
                    "another user's tag is 400"
                    response

                let body = JsonObject ()
                body["target"] <- JsonNode.Parse """{"$type":"Tag"}"""
                body["transactionIds"] <- JsonArray (JsonValue.Create id)

                let! response =
                    TestHttp.postJson app.Client ApproveSuggestion.Path body
                    |> Async.AwaitTask

                expectStatus
                    HttpStatusCode.BadRequest
                    "no tag id is 400"
                    response

                let tooMany =
                    List.init (ReadQueue.BatchSize + 1) (fun _ ->
                        Guid.CreateVersion7 ())

                let! response = approve app.Client RuleTarget.Transfer tooMany

                expectStatus
                    HttpStatusCode.BadRequest
                    "more than a batch is 400"
                    response
            }
        ]
