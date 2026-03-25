using PayloadForge.Internal;

namespace PayloadForge;

public sealed class PayloadForgeGenerator
{
    private readonly RegexStringGenerator _regexGenerator;
    private readonly StructuredTemplateGenerator _templateGenerator;

    public PayloadForgeGenerator()
        : this(seed: null)
    {
    }

    public PayloadForgeGenerator(int? seed)
    {
        var random = seed.HasValue ? new Random(seed.Value) : Random.Shared;
        _regexGenerator = new RegexStringGenerator(random);
        var placeholderEngine = new PlaceholderEngine(random, _regexGenerator);
        _templateGenerator = new StructuredTemplateGenerator(random, placeholderEngine);
    }

    public IReadOnlyList<string> GenerateString(string regex, int quantity) =>
        GenerateMany(regex, quantity, _regexGenerator.Generate);

    public IReadOnlyList<string> GenerateJson(string jsonTemplate, int quantity) =>
        GenerateMany(jsonTemplate, quantity, _templateGenerator.GenerateJson);

    public IReadOnlyList<string> GenerateXml(string xmlTemplate, int quantity) =>
        GenerateMany(xmlTemplate, quantity, _templateGenerator.GenerateXml);

    public IReadOnlyList<string> GenerateYaml(string yamlTemplate, int quantity) =>
        GenerateMany(yamlTemplate, quantity, _templateGenerator.GenerateYaml);

    private static IReadOnlyList<string> GenerateMany(
        string input,
        int quantity,
        Func<string, string> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(input);

        if (quantity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(quantity), "Quantity must be zero or greater.");
        }

        if (quantity == 0)
        {
            return Array.Empty<string>();
        }

        var results = new List<string>(quantity);
        for (var index = 0; index < quantity; index++)
        {
            results.Add(factory(input));
        }

        return results;
    }
}
