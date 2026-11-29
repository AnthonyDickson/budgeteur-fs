namespace Budgeteur.Feature.Account

open System
open System.ComponentModel.DataAnnotations

open Budgeteur.Domain.Account
open Budgeteur.Domain.Term

/// <summary>A balance entered by hand, recorded as an observation.</summary>
type BalanceEntryRequest = {
    /// <summary>Signed: positive is an asset (owned), negative a liability
    /// (owed).</summary>
    Balance : decimal

    /// <summary>The date the balance is accurate as of. At most one day after
    /// the server's UTC date. Replaces any balance on the same date.</summary>
    AsOf : DateOnly
}

/// <summary>The details an account is created and updated with.</summary>
type AccountDetailsRequest = {
    /// <summary>The user's alias for the account.</summary>
    [<MinLength(1)>]
    [<MaxLength(AccountName.MaxLength)>]
    Name : string

    /// <summary>The number statements identify the account by: an NZ bank
    /// account number or a masked card number. None, or blank, for an
    /// account without one.</summary>
    Number : string option

    /// <summary>Whether the account is current or non-current.</summary>
    Term : Term
}

/// <summary>Validation shared by the slice's requests.</summary>
module AccountRequest =
    open FsToolkit.ErrorHandling

    open Budgeteur.Shared.DomainError

    let private parseNumber (number : string option) =
        match number with
        | Some number when not (String.IsNullOrWhiteSpace number) ->
            AccountNumber.create number |> Result.map Some
        | _ -> Ok None

    /// <summary>Validate an account's details: its name, number (blank is
    /// none), and term.</summary>
    let details
        (id : Guid)
        (request : AccountDetailsRequest)
        : Validation<Account, DomainError> =
        validation {
            let! name = AccountName.create request.Name
            and! number = parseNumber request.Number

            return {
                Id = id
                Number = number
                Name = name
                Term = request.Term
                ClosedOn = None
            }
        }

    /// <summary>Validate a balance entry as of the instant <c>now</c>, which
    /// bounds its as-of date.</summary>
    let balance (now : DateTimeOffset) (entry : BalanceEntryRequest) =
        BalanceObservation.create now entry.AsOf entry.Balance
