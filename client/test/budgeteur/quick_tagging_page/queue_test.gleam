import budgeteur/quick_tagging_page/queue.{
  Queue, Suggestion, SuggestionCount, TagTarget, TransferTarget,
}
import gleam/json
import gleam/list
import gleam/option.{None, Some}
import gleeunit/should
import youid/uuid

const tag_id = "00000000-0000-0000-0000-0000000000aa"

pub fn suggestions_and_counts_read_their_targets_test() {
  let assert Ok(tag) = uuid.from_string(tag_id)

  let assert Ok(Queue(transactions: [transaction], total: 1, suggestions:)) =
    json.parse(
      "{\"transactions\":[{\"id\":\"00000000-0000-0000-0000-000000000001\","
        <> "\"amount\":\"-4.50\",\"description\":\"Coffee\","
        <> "\"date\":\"2026-03-01\",\"accountName\":null,"
        <> "\"suggestion\":{\"target\":{\"$type\":\"Tag\",\"tagId\":\""
        <> tag_id
        <> "\"},\"pattern\":\"COFFEE\"}}],\"total\":1,\"suggestions\":["
        <> "{\"target\":{\"$type\":\"Tag\",\"tagId\":\""
        <> tag_id
        <> "\"},\"count\":1},{\"target\":\"Transfer\",\"count\":2}]}",
      queue.decoder(),
    )

  transaction.suggestion
  |> should.equal(Some(Suggestion(target: TagTarget(tag), pattern: "COFFEE")))
  suggestions
  |> should.equal([
    SuggestionCount(target: TagTarget(tag), count: 1),
    SuggestionCount(target: TransferTarget, count: 2),
  ])
}

pub fn the_request_names_the_filter_target_or_none_test() {
  let assert Ok(tag) = uuid.from_string(tag_id)

  list.map([None, Some(TransferTarget), Some(TagTarget(tag))], fn(filter) {
    queue.request_json(filter) |> json.to_string
  })
  |> should.equal([
    "{\"target\":null}",
    "{\"target\":\"Transfer\"}",
    "{\"target\":{\"$type\":\"Tag\",\"tagId\":\"" <> tag_id <> "\"}}",
  ])
}
