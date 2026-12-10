using AdminKit.Data;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Tests.Data;

public sealed class AdminDbErrorsTests
{
    [Fact]
    public void An_exception_without_a_database_error_is_none()
    {
        Assert.Equal(AdminDbError.None, AdminDbErrors.Classify(null));
        Assert.Equal(AdminDbError.None, AdminDbErrors.Classify(new DbUpdateException("x", new InvalidOperationException())));
    }

    [Theory]
    [InlineData("23505", false, "Unique")]
    [InlineData("23503", false, "ForeignKey")]
    [InlineData("23503", true, "InUse")]
    [InlineData("23001", true, "InUse")]
    [InlineData("42501", false, "Guard")]
    [InlineData("22001", false, "None")]
    public void Sql_state_of_the_inner_exception_is_classified(string sqlState, bool delete, string expected) =>
        Assert.Equal(expected, AdminDbErrors.Classify(new DbUpdateException("x", new StateException(sqlState)), delete).ToString());

    private sealed class StateException(string sqlState) : System.Data.Common.DbException("db")
    {
        public override string? SqlState => sqlState;
    }
}
