namespace Budgeteur.Feature.Rule

open System

open Budgeteur.Domain.Rule

type RuleResponse = {
    Id : Guid
    Pattern : string

    /// <summary>What the rule proposes when it wins. A tag rule's tag is
    /// applied by auto-tagging; a transfer rule's transfer is only suggested
    /// in quick tagging.</summary>
    Target : RuleTarget
}

module RuleResponse =
    let fromDomain (rule : Rule) : RuleResponse = {
        Id = rule.Id
        Pattern = RulePattern.value rule.Pattern
        Target = rule.Target
    }
