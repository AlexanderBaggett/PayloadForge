using System.Text;
using System.Text.RegularExpressions;

namespace PayloadForge.Internal;

internal sealed class RegexStringGenerator(Random random)
{
    private static readonly char[] Digits = "0123456789".ToCharArray();
    private static readonly char[] WordCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_".ToCharArray();
    private static readonly char[] WhitespaceCharacters = [' ', '\t'];
    private static readonly char[] PrintableCharacters =
        Enumerable.Range(32, 95).Select(value => (char)value).ToArray();

    private readonly Random _random = random;

    public string Generate(string pattern)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);

        var parser = new Parser(pattern);
        var root = parser.Parse();
        var value = root.Generate(_random);

        var validationPattern = $"^(?:{pattern})$";
        if (!Regex.IsMatch(value, validationPattern, RegexOptions.CultureInvariant))
        {
            throw new InvalidOperationException(
                $"The generated value '{value}' does not satisfy the pattern '{pattern}'.");
        }

        return value;
    }

    private interface IPatternNode
    {
        string Generate(Random random);
    }

    private sealed class EmptyNode : IPatternNode
    {
        public static readonly EmptyNode Instance = new();

        public string Generate(Random random) => string.Empty;
    }

    private sealed class LiteralNode : IPatternNode
    {
        private readonly string _value;

        public LiteralNode(string value)
        {
            _value = value;
        }

        public string Generate(Random random) => _value;
    }

    private sealed class CharacterSetNode : IPatternNode
    {
        private readonly char[] _choices;

        public CharacterSetNode(IEnumerable<char> choices)
        {
            _choices = choices.Distinct().ToArray();

            if (_choices.Length == 0)
            {
                throw new FormatException("Character sets must contain at least one candidate character.");
            }
        }

        public string Generate(Random random) => _choices[random.Next(_choices.Length)].ToString();
    }

    private sealed class SequenceNode : IPatternNode
    {
        private readonly IReadOnlyList<IPatternNode> _nodes;

        public SequenceNode(IReadOnlyList<IPatternNode> nodes)
        {
            _nodes = nodes;
        }

        public string Generate(Random random)
        {
            var builder = new StringBuilder();
            foreach (var node in _nodes)
            {
                builder.Append(node.Generate(random));
            }

            return builder.ToString();
        }
    }

    private sealed class AlternationNode : IPatternNode
    {
        private readonly IReadOnlyList<IPatternNode> _options;

        public AlternationNode(IReadOnlyList<IPatternNode> options)
        {
            _options = options;
        }

        public string Generate(Random random) => _options[random.Next(_options.Count)].Generate(random);
    }

    private sealed class RepeatNode : IPatternNode
    {
        private readonly IPatternNode _node;
        private readonly int _min;
        private readonly int _max;

        public RepeatNode(IPatternNode node, int min, int max)
        {
            _node = node;
            _min = min;
            _max = max;
        }

        public string Generate(Random random)
        {
            var count = random.Next(_min, _max + 1);
            var builder = new StringBuilder();
            for (var index = 0; index < count; index++)
            {
                builder.Append(_node.Generate(random));
            }

            return builder.ToString();
        }
    }

    private sealed class Parser
    {
        private const int DefaultVariableQuantifierUpperBound = 6;
        private readonly string _pattern;
        private int _position;

        public Parser(string pattern)
        {
            _pattern = pattern;
        }

        public IPatternNode Parse()
        {
            var expression = ParseAlternation();
            if (!IsAtEnd)
            {
                throw new FormatException($"Unexpected token '{Current}' at index {_position}.");
            }

            return expression;
        }

        private IPatternNode ParseAlternation()
        {
            var options = new List<IPatternNode> { ParseSequence() };

            while (Match('|'))
            {
                options.Add(ParseSequence());
            }

            return options.Count == 1 ? options[0] : new AlternationNode(options);
        }

        private IPatternNode ParseSequence()
        {
            var nodes = new List<IPatternNode>();

            while (!IsAtEnd && Current is not ')' and not '|')
            {
                nodes.Add(ParseQuantifiedAtom());
            }

            return nodes.Count switch
            {
                0 => EmptyNode.Instance,
                1 => nodes[0],
                _ => new SequenceNode(nodes)
            };
        }

        private IPatternNode ParseQuantifiedAtom()
        {
            var atom = ParseAtom();

            if (IsAtEnd)
            {
                return atom;
            }

            return Current switch
            {
                '*' => ConsumeQuantifier(atom, 0, DefaultVariableQuantifierUpperBound),
                '+' => ConsumeQuantifier(atom, 1, DefaultVariableQuantifierUpperBound),
                '?' => ConsumeQuantifier(atom, 0, 1),
                '{' => ParseExplicitQuantifier(atom),
                _ => atom
            };
        }

        private IPatternNode ConsumeQuantifier(IPatternNode atom, int min, int max)
        {
            Advance();
            ConsumeLazyOrPossessiveModifierIfPresent();
            return new RepeatNode(atom, min, max);
        }

        private IPatternNode ParseExplicitQuantifier(IPatternNode atom)
        {
            Advance();
            var min = ParseNumber();
            var max = min;

            if (Match(','))
            {
                max = PeekIs('}') ? min + DefaultVariableQuantifierUpperBound : ParseNumber();
            }

            Expect('}');
            ConsumeLazyOrPossessiveModifierIfPresent();

            if (min > max)
            {
                throw new FormatException("Quantifier minimum cannot be greater than its maximum.");
            }

            return new RepeatNode(atom, min, max);
        }

        private void ConsumeLazyOrPossessiveModifierIfPresent()
        {
            if (!IsAtEnd && Current is '?' or '+')
            {
                Advance();
            }
        }

        private IPatternNode ParseAtom()
        {
            if (IsAtEnd)
            {
                return EmptyNode.Instance;
            }

            return Current switch
            {
                '^' => ConsumeAnchor(),
                '$' => ConsumeAnchor(),
                '.' => ConsumeWildcard(),
                '[' => ParseCharacterClass(),
                '(' => ParseGroup(),
                '\\' => ParseEscapeSequence(),
                _ => ParseLiteral()
            };
        }

        private IPatternNode ConsumeAnchor()
        {
            Advance();
            return EmptyNode.Instance;
        }

        private IPatternNode ConsumeWildcard()
        {
            Advance();
            return new CharacterSetNode(PrintableCharacters);
        }

        private IPatternNode ParseCharacterClass()
        {
            Expect('[');
            var negate = Match('^');
            var characters = new HashSet<char>();

            while (!IsAtEnd && Current != ']')
            {
                foreach (var value in ParseCharacterClassEntry())
                {
                    characters.Add(value);
                }
            }

            Expect(']');

            if (!negate)
            {
                return new CharacterSetNode(characters);
            }

            var negatedCharacters = PrintableCharacters.Except(characters);
            return new CharacterSetNode(negatedCharacters);
        }

        private IEnumerable<char> ParseCharacterClassEntry()
        {
            if (Current == '\\')
            {
                Advance();
                return ParseEscapedCharacterLiteralOrSet();
            }

            var firstValue = Advance();

            if (!IsAtEnd && Current == '-' && PeekNextIsRangeEndCandidate())
            {
                Advance();
                var rangeEnd = Current == '\\'
                    ? throw new FormatException("Character class ranges must use literal boundary characters.")
                    : Advance();

                if (rangeEnd < firstValue)
                {
                    throw new FormatException("Character class ranges must be declared in ascending order.");
                }

                return Enumerable.Range(firstValue, rangeEnd - firstValue + 1).Select(value => (char)value);
            }

            return [firstValue];
        }

        private bool PeekNextIsRangeEndCandidate() =>
            _position + 1 < _pattern.Length && _pattern[_position + 1] != ']';

        private IPatternNode ParseGroup()
        {
            Expect('(');

            if (Match('?'))
            {
                if (!Match(':'))
                {
                    throw new FormatException("Only non-capturing groups '(?:...)' are supported.");
                }
            }

            var node = ParseAlternation();
            Expect(')');
            return node;
        }

        private IPatternNode ParseEscapeSequence()
        {
            Expect('\\');
            var escaped = ParseEscapedCharacterLiteralOrSet();
            return escaped.Length == 1
                ? new LiteralNode(escaped[0].ToString())
                : new CharacterSetNode(escaped);
        }

        private char[] ParseEscapedCharacterLiteralOrSet()
        {
            if (IsAtEnd)
            {
                throw new FormatException("Regex pattern ended unexpectedly after an escape character.");
            }

            var escapedCharacter = Advance();

            return escapedCharacter switch
            {
                'd' => Digits,
                'D' => PrintableCharacters.Except(Digits).ToArray(),
                'w' => WordCharacters,
                'W' => PrintableCharacters.Except(WordCharacters).ToArray(),
                's' => WhitespaceCharacters,
                'S' => PrintableCharacters.Except(WhitespaceCharacters).ToArray(),
                't' => ['\t'],
                'r' => ['\r'],
                'n' => ['\n'],
                _ => [escapedCharacter]
            };
        }

        private IPatternNode ParseLiteral() => new LiteralNode(Advance().ToString());

        private int ParseNumber()
        {
            var start = _position;
            while (!IsAtEnd && char.IsAsciiDigit(Current))
            {
                Advance();
            }

            if (start == _position)
            {
                throw new FormatException($"Expected a number at index {start}.");
            }

            return int.Parse(_pattern[start.._position], System.Globalization.CultureInfo.InvariantCulture);
        }

        private bool Match(char value)
        {
            if (IsAtEnd || Current != value)
            {
                return false;
            }

            Advance();
            return true;
        }

        private bool PeekIs(char value) => !IsAtEnd && Current == value;

        private void Expect(char value)
        {
            if (!Match(value))
            {
                throw new FormatException($"Expected '{value}' at index {_position}.");
            }
        }

        private char Advance() => _pattern[_position++];

        private bool IsAtEnd => _position >= _pattern.Length;

        private char Current => _pattern[_position];
    }
}
