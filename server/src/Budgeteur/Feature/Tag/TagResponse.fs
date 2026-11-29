namespace Budgeteur.Feature.Tag

open System
open System.ComponentModel.DataAnnotations

open Budgeteur.Domain.Tag

type TagResponse = {
    Id : Guid
    [<MinLength(1)>]
    [<MaxLength(TagName.MaxLength)>]
    Name : string
    /// <summary>A Catppuccin accent colour, by name.</summary>
    Color : TagColor

    /// <summary>Which side of the income statement the tag's transactions are
    /// on.</summary>
    Kind : TagKind
}

module TagResponse =
    let fromDomain (tag : Tag) : TagResponse = {
        Id = tag.Id
        Name = TagName.value tag.Name
        Color = tag.Color
        Kind = tag.Kind
    }
