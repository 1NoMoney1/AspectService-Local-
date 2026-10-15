using AspectService.Infrastructure.Configuration;

namespace AspectService.Infrastructure.Tests;

public class FormulaTests
{
    private static readonly Dictionary<string, double> NoVariables = new();

    [Theory]
    [InlineData("42", 42)]
    [InlineData(".5", 0.5)]
    [InlineData("2 + 3 * 4", 14)]
    [InlineData("(2 + 3) * 4", 20)]
    [InlineData("10 / 4 - 1", 1.5)]
    [InlineData("-2 ^ 2", -4)]
    [InlineData("2 ^ 3 ^ 2", 512)]
    [InlineData("2 * -3", -6)]
    [InlineData("sqrt(16) + abs(-3) + min(1, 2) + max(1, 2) + pow(2, 3)", 18)]
    public void Evaluate_RespectsPrecedenceAndFunctions(string text, double expected)
    {
        Assert.Equal(expected, Formula.Parse(text).Evaluate(NoVariables), 9);
    }

    [Fact]
    public void ActivePowerFormula_UsesParameterValues()
    {
        var formula = Formula.Parse("sqrt(3) * voltage * current * power_factor / 1000");

        Assert.Equal(new[] { "voltage", "current", "power_factor" }, formula.Variables);
        var power = formula.Evaluate(new Dictionary<string, double>
        {
            ["voltage"] = 380,
            ["current"] = 22,
            ["power_factor"] = 0.85,
        });
        Assert.Equal(12.3, power, 1);
    }

    [Fact]
    public void Variables_AreListedOnceInOrderOfAppearance()
    {
        Assert.Equal(new[] { "x", "y" }, Formula.Parse("x * x + y - x").Variables);
    }

    [Theory]
    [InlineData("sum(sub.p)", 6)]
    [InlineData("avg(sub.p)", 2)]
    [InlineData("min(sub.p)", 1)]
    [InlineData("max(sub.p)", 3)]
    [InlineData("count(sub.p)", 3)]
    [InlineData("max(sub.p) - min(sub.p) + min(4, 5)", 6)]
    [InlineData("sum( sub.p ) / x", 3)]
    public void SubsystemAggregates_UseValuesOfAllSubsystems(string text, double expected)
    {
        var formula = Formula.Parse(text);
        string[] subsystems = ["a", "b", "c"];
        var values = new Dictionary<string, double> { ["a/p"] = 1, ["b/p"] = 2, ["c/p"] = 3, ["x"] = 2 };

        Assert.Equal(expected, formula.Evaluate(values, subsystems), 9);
    }

    [Fact]
    public void Inputs_ExpandSubsystemVariables()
    {
        var formula = Formula.Parse("sum(sub.active_power) + max(sub.winding_temperature) * k");

        Assert.Equal(new[] { "k" }, formula.Variables);
        Assert.Equal(new[] { "active_power", "winding_temperature" }, formula.SubsystemVariables);
        Assert.Equal(
            new[] { "k", "pump-01/active_power", "pump-02/active_power", "pump-01/winding_temperature", "pump-02/winding_temperature" },
            formula.Inputs(["pump-01", "pump-02"]));
    }

    [Fact]
    public void Aggregates_OfNoSubsystems()
    {
        Assert.Equal(0, Formula.Parse("sum(sub.p)").Evaluate(NoVariables, []));
        Assert.True(double.IsNaN(Formula.Parse("avg(sub.p)").Evaluate(NoVariables, [])));
    }

    [Theory]
    [InlineData("sub.p")]
    [InlineData("sqrt(sub.p)")]
    [InlineData("sum(p)")]
    [InlineData("sum(sub.)")]
    [InlineData("sum(sub.p, sub.q)")]
    public void SubsystemVariables_AreOnlyAllowedInAggregates(string text)
    {
        Assert.Throws<FormatException>(() => Formula.Parse(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("2 +")]
    [InlineData("(1 + 2")]
    [InlineData("1 + 2)")]
    [InlineData("1 $ 2")]
    [InlineData("1..2")]
    [InlineData("foo(1)")]
    [InlineData("sqrt(1, 2)")]
    public void Parse_RejectsInvalidFormula(string text)
    {
        var error = Assert.Throws<FormatException>(() => Formula.Parse(text));
        Assert.Contains("позиция", error.Message);
    }
}
