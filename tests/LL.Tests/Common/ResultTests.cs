using LL.Core.Common;
using Xunit;

namespace LL.Tests.Common;

public sealed class ResultTests
{
    [Fact]
    public void Success_NonGeneric_SetsIsSuccessAndNullError()
    {
        Result result = Result.Success();

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Null(result.Error);
        Assert.Equal("ok", result.Match(static () => "ok", static _ => "err"));
    }

    [Fact]
    public void Failure_NonGeneric_SetsErrorAndCallsOnFailure()
    {
        Result result = Result.Failure("io.error", "Disk full");

        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.Equal(new Error("io.error", "Disk full"), result.Error);
        Assert.Equal("io.error", result.Match(static () => "ok", static e => e.Code));
    }

    [Fact]
    public void Map_SuccessGenericResult_TransformsValue()
    {
        Result<int> result = Result<int>.Success(21).Map(static x => x * 2);

        Assert.True(result.IsSuccess);
        Assert.Equal(42, result.Value);
        Assert.Equal(42, result.Match(static v => v, static _ => -1));
    }

    [Fact]
    public void Value_FailedGenericResult_ThrowsInvalidOperationException()
    {
        Result<int> failed = Result<int>.Failure("test.fail", "Broken").Map(static x => x + 1);

        Assert.True(failed.IsFailure);
        Assert.Equal("test.fail", failed.Error?.Code);
        Assert.Throws<InvalidOperationException>(() => _ = failed.Value);
        Assert.Equal("Broken", failed.Match(static _ => "ok", static e => e.Message));
    }
}
