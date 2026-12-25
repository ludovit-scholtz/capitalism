using Api.Security;
using HotChocolate;
using Microsoft.EntityFrameworkCore;

namespace Api.Tests;

public sealed class ConcurrentModificationErrorFilterTests
{
    [Fact]
    public void Apply_GivesALostRaceACodeAndLeavesOtherErrorsAlone()
    {
        var lost = ErrorBuilder.New().SetMessage("Unexpected Execution Error").SetException(new DbUpdateConcurrencyException()).Build();
        var other = ErrorBuilder.New().SetMessage("Unexpected Execution Error").SetException(new InvalidOperationException()).Build();

        Assert.Equal("CONCURRENT_MODIFICATION", ConcurrentModificationErrorFilter.Apply(lost).Code);
        Assert.Same(other, ConcurrentModificationErrorFilter.Apply(other));
    }
}
