namespace AdminKit.Tests;

public sealed class AdminActorTests
{
    [Fact]
    public void System_actor_has_the_job_in_its_id()
    {
        var actor = AdminActor.System("cli");

        Assert.Equal("system:cli", actor.Id);
        Assert.Equal("system:cli", actor.DisplayName);
        Assert.Equal(AdminActorKind.System, actor.Kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void System_actor_needs_a_job_name(string? job)
    {
        Assert.ThrowsAny<ArgumentException>(() => AdminActor.System(job!));
    }

    [Fact]
    public void Anonymous_actor_has_the_anonymous_kind()
    {
        Assert.Equal(AdminActorKind.Anonymous, AdminActor.Anonymous.Kind);
        Assert.Same(AdminActor.Anonymous, AdminActor.Anonymous);
    }
}
