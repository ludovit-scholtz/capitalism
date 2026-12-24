using Api.Data.Entities;

namespace Api.Utilities;

/// <summary>
/// Money on a bank deposit account is a claim on that bank: the cash itself already sits with the bank and counts in its
/// total deposits. Spending the deposit row directly would duplicate the money, so it leaves only through a withdrawal.
/// </summary>
public static class BankDepositGuard
{
    public static bool IsDeposit(BankAccount account) => account.DepositedAtTick.HasValue;

    public static void ThrowIfDeposit(BankAccount account)
    {
        if (IsDeposit(account))
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("This money is deposited at a bank. Withdraw it before spending it.")
                    .SetCode("BANK_DEPOSIT_LOCKED")
                    .Build());
        }
    }
}
