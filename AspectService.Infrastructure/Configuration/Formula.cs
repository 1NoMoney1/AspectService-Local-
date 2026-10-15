using System.Globalization;
using AspectService.Domain.Model;

namespace AspectService.Infrastructure.Configuration;

/// <summary>
/// Формула оператора Eval, записанная в конфигурации двойника, например
/// <c>sqrt(3) * voltage * current * power_factor / 1000</c> или <c>sum(sub.active_power)</c>.
/// </summary>
/// <remarks>
/// Поддерживаются числа, идентификаторы параметров, операции <c>+ - * / ^</c>, скобки,
/// функции <c>sqrt</c>, <c>abs</c>, <c>min</c>, <c>max</c>, <c>pow</c> и агрегаты по подсистемам
/// <c>sum</c>, <c>avg</c>, <c>min</c>, <c>max</c>, <c>count</c> с аргументом <c>sub.параметр</c>
/// (значения параметра во всех подсистемах объекта, P_sub).
/// </remarks>
public sealed class Formula
{
    private const string SubsystemPrefix = "sub";

    private static readonly Dictionary<string, (int Arity, Func<double[], double> Apply)> Functions = new()
    {
        ["sqrt"] = (1, a => Math.Sqrt(a[0])),
        ["abs"] = (1, a => Math.Abs(a[0])),
        ["min"] = (2, a => Math.Min(a[0], a[1])),
        ["max"] = (2, a => Math.Max(a[0], a[1])),
        ["pow"] = (2, a => Math.Pow(a[0], a[1])),
    };

    // Для пустого набора подсистем avg, min и max не определены (NaN), и значение не вычисляется.
    private static readonly Dictionary<string, Func<IReadOnlyList<double>, double>> Aggregates = new()
    {
        ["sum"] = values => values.Sum(),
        ["avg"] = values => values.Count == 0 ? double.NaN : values.Average(),
        ["min"] = values => values.Count == 0 ? double.NaN : values.Min(),
        ["max"] = values => values.Count == 0 ? double.NaN : values.Max(),
        ["count"] = values => values.Count,
    };

    private readonly Node _root;

    private Formula(string text, Node root, IReadOnlyList<string> variables, IReadOnlyList<string> subsystemVariables)
    {
        Text = text;
        _root = root;
        Variables = variables;
        SubsystemVariables = subsystemVariables;
    }

    public string Text { get; }

    /// <summary>Идентификаторы параметров объекта в порядке первого появления в формуле.</summary>
    public IReadOnlyList<string> Variables { get; }

    /// <summary>Параметры подсистем, используемые как <c>sub.параметр</c>.</summary>
    public IReadOnlyList<string> SubsystemVariables { get; }

    /// <exception cref="FormatException">Синтаксическая ошибка.</exception>
    public static Formula Parse(string text)
    {
        var parser = new Parser(text);
        var root = parser.ParseExpression();
        parser.ExpectEnd();
        return new Formula(text, root, parser.Variables, parser.SubsystemVariables);
    }

    /// <summary>
    /// Входные параметры Eval для объекта с заданными подсистемами: свои параметры и ссылки
    /// <c>подсистема/параметр</c> для каждого <c>sub.параметр</c>.
    /// </summary>
    public IReadOnlyList<string> Inputs(IReadOnlyList<string> subsystems) =>
        Variables
            .Concat(SubsystemVariables.SelectMany(parameter => subsystems.Select(child => Reference(child, parameter))))
            .ToList();

    /// <param name="variables">Значения входов по идентификаторам из <see cref="Inputs"/>.</param>
    /// <param name="subsystems">Идентификаторы подсистем объекта.</param>
    public double Evaluate(IReadOnlyDictionary<string, double> variables, IReadOnlyList<string>? subsystems = null) =>
        _root.Evaluate(new Context(variables, subsystems ?? []));

    public override string ToString() => Text;

    private static string Reference(string subsystem, string parameter) =>
        $"{subsystem}{TwinObject.SubsystemSeparator}{parameter}";

    private readonly record struct Context(IReadOnlyDictionary<string, double> Variables, IReadOnlyList<string> Subsystems);

    private abstract record Node
    {
        public abstract double Evaluate(Context context);
    }

    private sealed record NumberNode(double Value) : Node
    {
        public override double Evaluate(Context context) => Value;
    }

    private sealed record VariableNode(string Name) : Node
    {
        public override double Evaluate(Context context) => context.Variables[Name];
    }

    private sealed record NegateNode(Node Operand) : Node
    {
        public override double Evaluate(Context context) => -Operand.Evaluate(context);
    }

    private sealed record BinaryNode(char Operator, Node Left, Node Right) : Node
    {
        public override double Evaluate(Context context)
        {
            var left = Left.Evaluate(context);
            var right = Right.Evaluate(context);
            return Operator switch
            {
                '+' => left + right,
                '-' => left - right,
                '*' => left * right,
                '/' => left / right,
                '^' => Math.Pow(left, right),
                _ => throw new InvalidOperationException($"Неизвестная операция '{Operator}'."),
            };
        }
    }

    private sealed record CallNode(Func<double[], double> Function, Node[] Arguments) : Node
    {
        public override double Evaluate(Context context) =>
            Function(Arguments.Select(a => a.Evaluate(context)).ToArray());
    }

    private sealed record AggregateNode(Func<IReadOnlyList<double>, double> Aggregate, string Parameter) : Node
    {
        public override double Evaluate(Context context) =>
            Aggregate(context.Subsystems.Select(child => context.Variables[Reference(child, Parameter)]).ToList());
    }

    /// <summary>
    /// Рекурсивный спуск:
    /// <code>
    /// expression := term (('+' | '-') term)*
    /// term       := unary (('*' | '/') unary)*
    /// unary      := '-' unary | power
    /// power      := primary ('^' unary)?
    /// primary    := number | identifier | identifier '(' arguments ')' | aggregate | '(' expression ')'
    /// aggregate  := ('sum' | 'avg' | 'min' | 'max' | 'count') '(' 'sub' '.' identifier ')'
    /// </code>
    /// </summary>
    private sealed class Parser
    {
        private readonly string _text;
        private readonly List<string> _variables = new();
        private readonly List<string> _subsystemVariables = new();
        private int _position;

        public Parser(string text)
        {
            _text = text;
        }

        public IReadOnlyList<string> Variables => _variables;

        public IReadOnlyList<string> SubsystemVariables => _subsystemVariables;

        public Node ParseExpression()
        {
            var node = ParseTerm();
            while (TryConsume('+') || TryConsume('-'))
            {
                var op = _text[_position - 1];
                node = new BinaryNode(op, node, ParseTerm());
            }

            return node;
        }

        public void ExpectEnd()
        {
            SkipWhitespace();
            if (_position < _text.Length)
                throw Error($"неожиданный символ '{_text[_position]}'");
        }

        private Node ParseTerm()
        {
            var node = ParseUnary();
            while (TryConsume('*') || TryConsume('/'))
            {
                var op = _text[_position - 1];
                node = new BinaryNode(op, node, ParseUnary());
            }

            return node;
        }

        private Node ParseUnary() => TryConsume('-') ? new NegateNode(ParseUnary()) : ParsePower();

        private Node ParsePower()
        {
            var node = ParsePrimary();
            return TryConsume('^') ? new BinaryNode('^', node, ParseUnary()) : node;
        }

        private Node ParsePrimary()
        {
            SkipWhitespace();
            if (_position >= _text.Length)
                throw Error("неожиданный конец формулы");

            var c = _text[_position];
            if (TryConsume('('))
            {
                var inner = ParseExpression();
                Expect(')');
                return inner;
            }

            if (char.IsDigit(c) || c == '.')
                return ParseNumber();

            if (char.IsLetter(c) || c == '_')
                return ParseIdentifier();

            throw Error($"неожиданный символ '{c}'");
        }

        private Node ParseNumber()
        {
            var start = _position;
            while (_position < _text.Length && (char.IsDigit(_text[_position]) || _text[_position] == '.'))
                _position++;

            var token = _text[start.._position];
            if (!double.TryParse(token, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
                throw Error($"некорректное число '{token}'", start);

            return new NumberNode(value);
        }

        private Node ParseIdentifier()
        {
            var start = _position;
            var name = ReadName();

            if (IsSubsystemVariableAhead(name))
                throw Error($"«{SubsystemPrefix}.параметр» допускается только как аргумент {string.Join(", ", Aggregates.Keys)}", start);

            if (!TryConsume('('))
            {
                if (!_variables.Contains(name))
                    _variables.Add(name);
                return new VariableNode(name);
            }

            if (Aggregates.TryGetValue(name, out var aggregate) && TryParseSubsystemVariable() is { } parameter)
            {
                Expect(')');
                return new AggregateNode(aggregate, parameter);
            }

            if (!Functions.TryGetValue(name, out var function))
                throw Error(Aggregates.ContainsKey(name)
                    ? $"функция '{name}' принимает аргумент {SubsystemPrefix}.параметр"
                    : $"неизвестная функция '{name}'", start);

            var arguments = new List<Node> { ParseExpression() };
            while (TryConsume(','))
                arguments.Add(ParseExpression());
            Expect(')');

            if (arguments.Count != function.Arity)
                throw Error($"функция '{name}' принимает аргументов: {function.Arity}, передано: {arguments.Count}", start);

            return new CallNode(function.Apply, arguments.ToArray());
        }

        /// <summary>Разбирает <c>sub.параметр</c>, если он стоит в текущей позиции.</summary>
        private string? TryParseSubsystemVariable()
        {
            SkipWhitespace();
            var start = _position;
            if (_position >= _text.Length || !char.IsLetter(_text[_position]))
                return null;

            if (!IsSubsystemVariableAhead(ReadName()))
            {
                _position = start;
                return null;
            }

            _position++;
            if (_position >= _text.Length || !(char.IsLetter(_text[_position]) || _text[_position] == '_'))
                throw Error($"после «{SubsystemPrefix}.» ожидается идентификатор параметра");

            var parameter = ReadName();
            if (!_subsystemVariables.Contains(parameter))
                _subsystemVariables.Add(parameter);
            return parameter;
        }

        private bool IsSubsystemVariableAhead(string name) =>
            name == SubsystemPrefix && _position < _text.Length && _text[_position] == '.';

        private string ReadName()
        {
            var start = _position;
            while (_position < _text.Length && (char.IsLetterOrDigit(_text[_position]) || _text[_position] == '_'))
                _position++;
            return _text[start.._position];
        }

        private bool TryConsume(char expected)
        {
            SkipWhitespace();
            if (_position >= _text.Length || _text[_position] != expected)
                return false;

            _position++;
            return true;
        }

        private void Expect(char expected)
        {
            if (!TryConsume(expected))
                throw Error($"ожидался символ '{expected}'");
        }

        private void SkipWhitespace()
        {
            while (_position < _text.Length && char.IsWhiteSpace(_text[_position]))
                _position++;
        }

        private FormatException Error(string message, int? position = null) =>
            new($"Ошибка в формуле «{_text}», позиция {(position ?? _position) + 1}: {message}.");
    }
}
