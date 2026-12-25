using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Security;

/// <summary>
/// Turns a lost optimistic-concurrency race that a mutation did not handle itself into an error the player can act on.
/// </summary>
public static class ConcurrentModificationErrorFilter
{
    public static IError Apply(IError error)
        => error.Exception is DbUpdateConcurrencyException
            ? ErrorBuilder.FromError(error)
                .SetMessage("Something changed at the same moment. Please try again.")
                .SetCode("CONCURRENT_MODIFICATION")
                .Build()
            : error;

    /// <summary>
    /// True when the race was over an account's balance. A mutation that reports lost races over its own
    /// object (a lot, an offer) leaves these to the filter above: nothing was wrong with the object.
    /// </summary>
    public static bool IsAboutBankAccount(this DbUpdateConcurrencyException exception)
        => exception.Entries.Any(entry => entry.Entity is BankAccount);
}
