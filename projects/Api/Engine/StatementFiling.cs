using Api.Data.Entities;

namespace Api.Engine;

/// <summary>Which account's statement a tick's ledger row belongs on: the one the money moved on.</summary>
internal static class StatementFiling
{
    /// <summary>
    /// The account's id, or null when it is not that company's, so that the save picks one of the company's own accounts
    /// instead of rejecting the row.
    /// </summary>
    public static Guid? IdFor(this BankAccount? account, Guid companyId)
        => account?.CompanyId == companyId ? account.Id : null;
}
