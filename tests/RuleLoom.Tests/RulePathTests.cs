using RuleLoom.Abstractions;

namespace RuleLoom.Tests;

public class RulePathTests
{
    [Theory]
    [InlineData("Price", PathKind.Variable, "current", "Price")]
    [InlineData("Address.City", PathKind.Variable, "current", "Address.City")]
    [InlineData("$current.Price", PathKind.Variable, "current", "Price")]
    [InlineData("$CURRENT", PathKind.Variable, "current", "")]
    [InlineData("$previous.Address.City", PathKind.Variable, "previous", "Address.City")]
    [InlineData("$Previous", PathKind.Variable, "previous", "")]
    [InlineData("$EVENT.Metadata.region", PathKind.Variable, "event", "Metadata.region")]
    [InlineData("@customer", PathKind.Context, "customer", "")]
    [InlineData("@Customer.Address.City", PathKind.Context, "Customer", "Address.City")]
    [InlineData("current.Price", PathKind.Variable, "current", "current.Price")]   // a plain property name
    public void Parse_ValidPaths_SplitKindNameAndProperty(string text, PathKind kind, string name, string property)
    {
        var path = RulePath.Parse(text);

        Assert.Equal((kind, name, property), (path.Kind, path.Name, path.Property));
        Assert.Equal(property.Length == 0 ? [] : property.Split('.'), path.Segments);
    }

    [Theory]
    [InlineData("#now", "Paths starting with '#' are reserved for functions: '#now'.")]
    [InlineData("@", "A context path needs a name after '@', e.g. '@customer.Tier': '@'.")]
    [InlineData("@.Tier", "A context path needs a name after '@', e.g. '@customer.Tier': '@.Tier'.")]
    [InlineData("$now.Price", "Unknown variable '$now' in path '$now.Price'. Use $current, $previous or $event.")]
    [InlineData("$current.@customer.Tier", "Contexts have no current or previous state; use '@customer.Tier' instead of '$current.@customer.Tier'.")]
    [InlineData("Lines[].Price", "'[' and ']' are reserved in paths (for list syntax): 'Lines[].Price'.")]
    [InlineData("Lines[0]", "'[' and ']' are reserved in paths (for list syntax): 'Lines[0]'.")]
    [InlineData("@customer.Tags]", "'[' and ']' are reserved in paths (for list syntax): '@customer.Tags]'.")]
    [InlineData("$event.Metadata[region]", "'[' and ']' are reserved in paths (for list syntax): '$event.Metadata[region]'.")]
    public void TryParse_InvalidPaths_ReturnTheReason(string text, string message)
    {
        Assert.False(RulePath.TryParse(text, out var path, out var error));
        Assert.Null(path);
        Assert.Equal(message, error);
        Assert.Equal(message, Assert.Throws<FormatException>(() => RulePath.Parse(text)).Message);
    }

    [Fact]
    public void InPreviousState_InCurrentState_SwitchTheStateOfTheSameProperty()
    {
        var current = RulePath.Parse("$current.Price");
        var previous = RulePath.Parse("$previous.Price");

        Assert.Equal(previous, current.InPreviousState());
        Assert.Same(current, current.InCurrentState());
        Assert.Equal(current, previous.InCurrentState());
        Assert.Same(previous, previous.InPreviousState());
    }

    [Theory]
    [InlineData("@customer.Tier")]
    [InlineData("$event.Subject")]
    [InlineData("$event")]
    public void InPreviousState_InCurrentState_PathsWithoutAState_AreNull(string text)
    {
        var path = RulePath.Parse(text);

        Assert.Null(path.InPreviousState());
        Assert.Null(path.InCurrentState());
    }

    [Theory]
    [InlineData("Price", "Price")]
    [InlineData("$Current.Price", "Price")]
    [InlineData("$CURRENT", "$current")]
    [InlineData("$Previous.Address.City", "$previous.Address.City")]
    [InlineData("@customer.Tier", "@customer.Tier")]
    [InlineData("$Event.Subject", "$event.Subject")]
    [InlineData("$event", "$event")]
    public void ToString_WritesTheCanonicalPath(string text, string canonical)
    {
        Assert.Equal(canonical, RulePath.Parse(text).ToString());
    }

    [Fact]
    public void Segments_CantBeChangedThroughTheSharedInstance()
    {
        var segments = RulePath.Parse("Address.City").Segments;

        Assert.IsNotType<string[]>(segments);
        Assert.Equal(["Address", "City"], segments);
    }

    [Fact]
    public void InPreviousState_ReturnsTheSameOtherStateEachTime()
    {
        var path = RulePath.Parse("Price");

        Assert.Same(path.InPreviousState(), path.InPreviousState());
    }

    [Theory]
    [InlineData("Price", "$current.Price")]
    [InlineData("$PREVIOUS.Price", "$previous.Price")]
    [InlineData("@customer.Tier", "@customer.Tier")]
    public void Equals_SameVariableOrContextAndProperty_AreEqual(string first, string second)
    {
        Assert.Equal(RulePath.Parse(first), RulePath.Parse(second));
        Assert.Equal(RulePath.Parse(first).GetHashCode(), RulePath.Parse(second).GetHashCode());
    }

    [Fact]
    public void Equals_DifferentVariables_AreNotEqual()
    {
        Assert.NotEqual(RulePath.Parse("$current.Price"), RulePath.Parse("$previous.Price"));
        Assert.NotEqual(RulePath.Parse("$event.Subject"), RulePath.Parse("Subject"));
    }
}
