import budgeteur/tagging_page/rule.{Rule, TagTarget, TransferTarget}
import gleam/json
import gleam/list
import gleeunit/should
import youid/uuid

const rule_id = "00000000-0000-0000-0000-000000000001"

const tag_id = "00000000-0000-0000-0000-0000000000aa"

fn decode(body: String) {
  json.parse(body, rule.rule_decoder())
}

pub fn a_tag_rule_reads_its_tag_from_the_target_test() {
  let assert Ok(id) = uuid.from_string(rule_id)
  let assert Ok(tag) = uuid.from_string(tag_id)

  decode(
    "{\"id\":\""
    <> rule_id
    <> "\",\"pattern\":\"STARBUCKS\","
    <> "\"target\":{\"$type\":\"Tag\",\"tagId\":\""
    <> tag_id
    <> "\"}}",
  )
  |> should.equal(Ok(Rule(id:, pattern: "STARBUCKS", target: TagTarget(tag))))
}

pub fn a_transfer_rule_reads_the_case_name_test() {
  let assert Ok(id) = uuid.from_string(rule_id)

  decode(
    "{\"id\":\""
    <> rule_id
    <> "\",\"pattern\":\"TO SAVINGS\","
    <> "\"target\":\"Transfer\"}",
  )
  |> should.equal(Ok(Rule(id:, pattern: "TO SAVINGS", target: TransferTarget)))
}

pub fn a_tag_target_without_its_tag_is_rejected_test() {
  let assert Error(_) =
    decode(
      "{\"id\":\""
      <> rule_id
      <> "\",\"pattern\":\"STARBUCKS\","
      <> "\"target\":{\"$type\":\"Tag\"}}",
    )
}

pub fn a_target_round_trips_test() {
  let assert Ok(tag) = uuid.from_string(tag_id)

  list.each([TagTarget(tag), TransferTarget], fn(target) {
    rule.target_to_json(target)
    |> json.to_string
    |> json.parse(rule.target_decoder())
    |> should.equal(Ok(target))
  })
}
