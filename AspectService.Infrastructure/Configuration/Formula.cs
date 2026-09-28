using System.Globalization;

namespace AspectService.Infrastructure.Configuration;

/// <summary>
/// Формула оператора Eval, записанная в конфигурации двойника, например
/// <c>sqrt(3) * voltage * current * power_factor / 1000</c>.
/// </summary>
/// <remarks>
/// Поддерживаются числа, идентификаторы параметров, операции <c>+ - * / ^</c>, скобки
/// и функции <c>sqrt</c>, <c>abs</c>, <c>min</c>, <c>max</c>, <c>pow</c>.
/// Входные параметры Eval — все идентификаторы, встречающиеся в формуле.
/// </remarks>
public sealed class Formula
{
    private static readonly Dictionary<string, (int Arity, Func<double[], double> Apply)> Functions = new()
    {
        ["sqrt"] = (1, a => Math.Sqrt(a[0])),
        ["abs"] = (1, a => Math.Abs(a[0])),
        ["min"] = (2, a => Math.Min(a[0], a[1])),
        ["max"] = (2, a => Math.Max(a[0], a[1])),
        ["pow"] = (2, a => Math.Pow(a[0], a[1])),
    };

    private readonly Node _root;

    private Formula(string text, Node root, IReadOnlyList<string> variables)
    {
        Text = text;
        _root = root;
        Variables = variables;
    }

    public string Text { get; }

    /// <summary>Идентификаторы параметров в порядке первого появления в формуле.</summary>
    public IReadOnlyList<string> Variables { get; }

    /// <exception cref="FormatException">Синтаксическая ошибка.</exception>
    public static Formula Parse(string text)
    {
        var parser = new Parser(text);
        var root = parser.ParseExpression();
        parser.ExpectEnd();
        return new Formula(text, root, parser.Variables);
    }

    public double Evaluate(IReadOnlyDictionary<string, double> variables) => _root.Evaluate(variables);

    public override string ToString() => Text;

    private abstract record Node
    {
        public abstract double Evaluate(IReadOnlyDictionary<string, double> variables);
    }

    private sealed record NumberNode(double Value) : Node
    {
        public override double Evaluate(IReadOnlyDictionary<string, double> variables) => Value;
    }

    private sealed record VariableNode(string Name) : Node
    {
        public override double Evaluate(IReadOnlyDictionary<string, double> variables) => variables[Name];
    }

    private sealed record NegateNode(Node Operand) : Node
    {
        public override double Evaluate(IReadOnlyDictionary<string, double> variables) => -Operand.Evaluate(variables);
    }

    private sealed record BinaryNode(char Operator, Node Left, Node Right) : Node
    {
        public override double Evaluate(IReadOnlyDictionary<string, double> variables)
        {
            var left = Left.Evaluate(variables);
            var right = Right.Evaluate(variables);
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
        public override double Evaluate(IReadOnlyDictionary<string, double> variables) =>
            Function(Arguments.Select(a => a.Evaluate(variables)).ToArray());
    }

    /// <summary>
    /// Рекурсивный спуск:
    /// <code>
    /// expression := term (('+' | '-') term)*
    /// term       := unary (('*' | '/') unary)*
    /// unary      := '-' unary | power
    /// power      := primary ('^' unary)?
    /// primary    := number | identifier | identifier '(' arguments ')' | '(' expression ')'
    /// </code>
    /// </summary>
    private sealed class Parser
    {
        private readonly string _text;
        private readonly List<string> _variables = new();
        private int _position;

        public Parser(string text)
        {
            _text = text;
        }

        public IReadOnlyList<string> Variables => _variables;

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
            while (_position < _text.Length && (char.IsLetterOrDigit(_text[_position]) || _text[_position] == '_'))
                _position++;

            var name = _text[start.._position];
            if (!TryConsume('('))
            {
                if (!_variables.Contains(name))
                    _variables.Add(name);
                return new VariableNode(name);
            }

            if (!Functions.TryGetValue(name, out var function))
                throw Error($"неизвестная функция '{name}'", start);

            var arguments = new List<Node> { ParseExpression() };
            while (TryConsume(','))
                arguments.Add(ParseExpression());
            Expect(')');

            if (arguments.Count != function.Arity)
                throw Error($"функция '{name}' принимает аргументов: {function.Arity}, передано: {arguments.Count}", start);

            return new CallNode(function.Apply, arguments.ToArray());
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
