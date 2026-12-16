using Sentinel.Domain;

namespace Sentinel.UnitTests.Domain;

[Trait("Category", "Unit")]
[Trait("Id", "PL-24")]
public sealed class SharedRulesTests
{
    [Theory]
    [InlineData("short", 10, "short")]
    [InlineData("exactly ten", 11, "exactly ten")]
    [InlineData("cut here", 3, "cut")]
    [InlineData("ab\U0001F600", 3, "ab")] // half an emoji is not valid text, and Postgres refuses it
    [InlineData("ab\U0001F600", 4, "ab\U0001F600")]
    [InlineData("text", 0, "")]
    public void Truncate_AnyText_FitsAndStaysValid(string text, int max, string expected) => text.Truncate(max).ShouldBe(expected);

    [Theory]
    [InlineData("staging", true)]
    [InlineData("production", true)]
    [InlineData("Production", false)]
    [InlineData("qa", false)]
    [InlineData(null, false)]
    public void IsKnown_Name_OnlyTheTwoEnvironments(string? name, bool expected) => EnvironmentNames.IsKnown(name).ShouldBe(expected);
}
