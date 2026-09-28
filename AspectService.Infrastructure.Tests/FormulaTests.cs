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
