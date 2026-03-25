using System.Globalization;
using System.Text;

namespace PayloadForge.Internal;

internal sealed class PlaceholderEngine
{
    private static readonly HashSet<string> NullableCommands =
    [
        "oneof",
        "int",
        "decimal",
        "bool"
    ];

    private static readonly string[] EmailUserFragments =
    [
        "alex", "jamie", "taylor", "morgan", "riley", "skyler", "casey", "drew"
    ];

    private static readonly string[] EmailDomains =
    [
        "example.com", "testmail.dev", "payloadforge.io", "sample.net"
    ];

    private readonly Random _random;
    private readonly RegexStringGenerator _regexGenerator;

    public PlaceholderEngine(Random random, RegexStringGenerator regexGenerator)
    {
        _random = random;
        _regexGenerator = regexGenerator;
    }

    public ResolvedValue Resolve(string input)
    {
        var placeholders = FindPlaceholders(input);
        if (placeholders.Count == 0)
        {
            return new ResolvedValue(input);
        }

        if (placeholders.Count == 1 && placeholders[0].Start == 0 && placeholders[0].Length == input.Length)
        {
            return ResolveExpression(placeholders[0].Expression);
        }

        var builder = new StringBuilder();
        var currentIndex = 0;

        foreach (var placeholder in placeholders)
        {
            builder.Append(input, currentIndex, placeholder.Start - currentIndex);
            builder.Append(ResolveExpression(placeholder.Expression).AsText());
            currentIndex = placeholder.Start + placeholder.Length;
        }

        builder.Append(input, currentIndex, input.Length - currentIndex);
        return new ResolvedValue(builder.ToString());
    }

    private static List<PlaceholderSpan> FindPlaceholders(string input)
    {
        var placeholders = new List<PlaceholderSpan>();
        var index = 0;

        while (index < input.Length - 1)
        {
            if (input[index] != '{' || input[index + 1] != '{')
            {
                index++;
                continue;
            }

            var start = index;
            index += 2;
            var expressionStart = index;
            var braceDepth = 0;
            var inCharacterClass = false;

            while (index < input.Length)
            {
                if (input[index] == '\\' && index + 1 < input.Length)
                {
                    index += 2;
                    continue;
                }

                if (input[index] == '[')
                {
                    inCharacterClass = true;
                    index++;
                    continue;
                }

                if (input[index] == ']' && inCharacterClass)
                {
                    inCharacterClass = false;
                    index++;
                    continue;
                }

                if (!inCharacterClass && input[index] == '{')
                {
                    braceDepth++;
                    index++;
                    continue;
                }

                if (!inCharacterClass && input[index] == '}')
                {
                    if (braceDepth > 0)
                    {
                        braceDepth--;
                        index++;
                        continue;
                    }

                    if (index + 1 < input.Length && input[index + 1] == '}')
                    {
                        var expression = input[expressionStart..index];
                        placeholders.Add(new PlaceholderSpan(start, (index + 2) - start, expression));
                        index += 2;
                        goto NextSearch;
                    }
                }

                index++;
            }

            throw new FormatException("Unterminated placeholder expression.");

        NextSearch:
            continue;
        }

        return placeholders;
    }

    private ResolvedValue ResolveExpression(string expression)
    {
        var trimmedExpression = expression.Trim();

        var separatorIndex = trimmedExpression.IndexOf(':');
        var command = separatorIndex >= 0
            ? trimmedExpression[..separatorIndex].Trim()
            : trimmedExpression;
        var arguments = separatorIndex >= 0
            ? trimmedExpression[(separatorIndex + 1)..].Trim()
            : string.Empty;
        var normalizedCommand = command.ToLowerInvariant();
        var isNullable = normalizedCommand.EndsWith('?');
        var baseCommand = isNullable ? normalizedCommand[..^1] : normalizedCommand;

        if (isNullable && NullableCommands.Contains(baseCommand) && ShouldEmitNull())
        {
            return new ResolvedValue(null);
        }

        return baseCommand switch
        {
            "regex" => new ResolvedValue(_regexGenerator.Generate(arguments)),
            "faker" => ResolveFaker(arguments),
            "oneof" => new ResolvedValue(ResolveOneOf(arguments)),
            "int" => new ResolvedValue(ResolveInt(arguments)),
            "decimal" => new ResolvedValue(ResolveDecimal(arguments)),
            "guid" => new ResolvedValue(Guid.NewGuid().ToString()),
            "email" => new ResolvedValue(GenerateEmailAddress()),
            "bool" => new ResolvedValue(_random.Next(0, 2) == 1),
            _ => throw new FormatException($"Unsupported placeholder expression '{expression}'.")
        };
    }

    private ResolvedValue ResolveFaker(string fakerPath)
    {
        return fakerPath.Trim().ToLowerInvariant() switch
        {
            "internet.email" => new ResolvedValue(GenerateEmailAddress()),
            _ => throw new FormatException($"Unsupported faker expression 'faker:{fakerPath}'.")
        };
    }

    private string ResolveOneOf(string arguments)
    {
        var options = SplitArguments(arguments);
        if (options.Length == 0)
        {
            throw new FormatException("The oneof placeholder requires at least one value.");
        }

        return options[_random.Next(options.Length)];
    }

    private int ResolveInt(string arguments)
    {
        var values = SplitArguments(arguments);
        if (values.Length != 2)
        {
            throw new FormatException("The int placeholder expects 'min,max'.");
        }

        var min = int.Parse(values[0], CultureInfo.InvariantCulture);
        var max = int.Parse(values[1], CultureInfo.InvariantCulture);

        if (min > max)
        {
            throw new FormatException("The int placeholder requires min to be less than or equal to max.");
        }

        return _random.Next(min, max + 1);
    }

    private decimal ResolveDecimal(string arguments)
    {
        var values = SplitArguments(arguments);
        if (values.Length is < 2 or > 3)
        {
            throw new FormatException("The decimal placeholder expects 'min,max[,scale]'.");
        }

        var min = decimal.Parse(values[0], CultureInfo.InvariantCulture);
        var max = decimal.Parse(values[1], CultureInfo.InvariantCulture);
        var scale = values.Length == 3
            ? int.Parse(values[2], CultureInfo.InvariantCulture)
            : 2;

        if (min > max)
        {
            throw new FormatException("The decimal placeholder requires min to be less than or equal to max.");
        }

        var sample = (decimal)_random.NextDouble();
        var generated = min + ((max - min) * sample);
        return decimal.Round(generated, scale, MidpointRounding.AwayFromZero);
    }

    private string GenerateEmailAddress()
    {
        var user = EmailUserFragments[_random.Next(EmailUserFragments.Length)];
        var suffix = _random.Next(100, 1000);
        var domain = EmailDomains[_random.Next(EmailDomains.Length)];
        return $"{user}{suffix}@{domain}";
    }

    private bool ShouldEmitNull() => _random.Next(0, 2) == 0;

    private static string[] SplitArguments(string arguments) =>
        arguments.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}

internal sealed record ResolvedValue(object? Value)
{
    public string AsText() =>
        Value switch
        {
            null => string.Empty,
            bool boolean => boolean ? "true" : "false",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => Value.ToString() ?? string.Empty
        };
}

internal readonly record struct PlaceholderSpan(int Start, int Length, string Expression);
