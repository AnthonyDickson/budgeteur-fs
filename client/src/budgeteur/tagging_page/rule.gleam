import budgeteur/shared/uuid as uuid_codec
import gleam/dynamic/decode
import gleam/json
import youid/uuid.{type Uuid}

pub type Rule {
  Rule(
    // Unique identifier for the rule.
    id: Uuid,
    // Literal substring matched against transaction descriptions.
    pattern: String,
    // What the rule proposes for matching transactions.
    target: Target,
  )
}

/// What a rule proposes when it wins. Auto-tagging applies a rule's tag; a
/// rule's transfer is only suggested in quick tagging.
pub type Target {
  TagTarget(tag_id: Uuid)
  TransferTarget
}

pub fn rule_decoder() -> decode.Decoder(Rule) {
  use id <- decode.field("id", uuid_codec.decoder())
  use pattern <- decode.field("pattern", decode.string)
  use target <- decode.field("target", target_decoder())
  decode.success(Rule(id:, pattern:, target:))
}

/// The server sends a target as a union: `"Transfer"`, or an object naming
/// the `Tag` case in `$type` with its `tagId`.
pub fn target_decoder() -> decode.Decoder(Target) {
  let transfer = {
    use name <- decode.then(decode.string)
    case name {
      "Transfer" -> decode.success(TransferTarget)
      _ -> decode.failure(TransferTarget, "Target")
    }
  }
  let tag = {
    use case_name <- decode.field("$type", decode.string)
    case case_name {
      "Tag" -> {
        use tag_id <- decode.field("tagId", uuid_codec.decoder())
        decode.success(TagTarget(tag_id))
      }
      _ -> decode.failure(TransferTarget, "Target")
    }
  }
  decode.one_of(transfer, [tag])
}

/// The target as the server reads it, the shape `target_decoder` reads.
pub fn target_to_json(target: Target) -> json.Json {
  case target {
    TagTarget(tag_id:) ->
      json.object([
        #("$type", json.string("Tag")),
        #("tagId", json.string(uuid.to_string(tag_id))),
      ])
    TransferTarget -> json.string("Transfer")
  }
}

/// Whether the rule proposes the tag.
pub fn targets_tag(rule: Rule, tag_id: Uuid) -> Bool {
  rule.target == TagTarget(tag_id)
}
