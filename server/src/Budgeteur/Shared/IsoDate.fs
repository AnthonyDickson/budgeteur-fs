namespace Budgeteur.Shared.IsoDate

/// <summary>Calendar dates in text outside JSON bodies, e.g. query
/// parameters, in the ISO-8601 form <c>yyyy-MM-dd</c>.</summary>
[<RequireQualifiedAccess>]
module IsoDate =
    open System
    open System.Globalization

    /// Parse an ISO-8601 date (e.g. 2026-08-09) regardless of the server's
    /// culture.
    let tryParse (dateString : string) : DateOnly option =
        match
            DateOnly.TryParseExact (
                dateString,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None
            )
        with
        | true, date -> Some date
        | false, _ -> None
