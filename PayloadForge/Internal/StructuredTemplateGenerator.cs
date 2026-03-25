using System.Collections;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using YamlDotNet.Serialization;

namespace PayloadForge.Internal;

internal sealed class StructuredTemplateGenerator
{
    private const string DynamicXmlElementNameAttribute = "payloadforge-name";
    private const string RepeatXmlElementAttribute = "payloadforge-repeat";
    private const string ArrayDirectivePrefix = "{{array:";
    private const string DirectiveSuffix = "}}";

    private readonly Random _random;
    private readonly PlaceholderEngine _placeholderEngine;
    private readonly IDeserializer _yamlDeserializer;
    private readonly ISerializer _yamlSerializer;

    public StructuredTemplateGenerator(Random random, PlaceholderEngine placeholderEngine)
    {
        _random = random;
        _placeholderEngine = placeholderEngine;
        _yamlDeserializer = new DeserializerBuilder().Build();
        _yamlSerializer = new SerializerBuilder().Build();
    }

    public string GenerateJson(string jsonTemplate)
    {
        var node = JsonNode.Parse(jsonTemplate) ?? throw new FormatException("JSON template cannot be empty.");
        var resolved = ResolveJsonNode(node);
        return resolved?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "null";
    }

    public string GenerateXml(string xmlTemplate)
    {
        var document = XDocument.Parse(xmlTemplate, LoadOptions.PreserveWhitespace);
        if (document.Root is null)
        {
            throw new FormatException("XML template must contain a root element.");
        }

        ResolveXmlElement(document.Root);
        return document.ToString(SaveOptions.DisableFormatting);
    }

    public string GenerateYaml(string yamlTemplate)
    {
        using var reader = new StringReader(yamlTemplate);
        var yamlObject = _yamlDeserializer.Deserialize(reader);
        var resolved = ResolveYamlValue(yamlObject);
        return _yamlSerializer.Serialize(resolved);
    }

    private JsonNode? ResolveJsonNode(JsonNode? node)
    {
        return node switch
        {
            null => null,
            JsonObject jsonObject => ResolveJsonObject(jsonObject),
            JsonArray jsonArray => ResolveJsonArray(jsonArray),
            JsonValue jsonValue => ResolveJsonValue(jsonValue),
            _ => node
        };
    }

    private JsonObject ResolveJsonObject(JsonObject jsonObject)
    {
        var resolved = new JsonObject();

        foreach (var property in jsonObject)
        {
            var resolvedPropertyName = _placeholderEngine.Resolve(property.Key).AsText();
            resolved[resolvedPropertyName] = ResolveJsonNode(property.Value);
        }

        return resolved;
    }

    private JsonArray ResolveJsonArray(JsonArray jsonArray)
    {
        if (TryGetJsonArrayTemplate(jsonArray, out var templateNode, out var repeatCount))
        {
            return CreateResolvedJsonArray(templateNode, repeatCount);
        }

        var resolved = new JsonArray();
        foreach (var item in jsonArray)
        {
            resolved.Add(ResolveJsonNode(item?.DeepClone()));
        }

        return resolved;
    }

    private JsonNode? ResolveJsonValue(JsonValue jsonValue)
    {
        if (!jsonValue.TryGetValue<string>(out var textValue))
        {
            return jsonValue.DeepClone();
        }

        var resolved = _placeholderEngine.Resolve(textValue);
        return CreateJsonScalar(resolved.Value);
    }

    private static JsonNode? CreateJsonScalar(object? value) =>
        value switch
        {
            null => null,
            string text => JsonValue.Create(text),
            bool boolean => JsonValue.Create(boolean),
            int integer => JsonValue.Create(integer),
            long longValue => JsonValue.Create(longValue),
            decimal decimalValue => JsonValue.Create(decimalValue),
            double doubleValue => JsonValue.Create(doubleValue),
            float floatValue => JsonValue.Create(floatValue),
            _ => JsonValue.Create(value.ToString())
        };

    private void ResolveXmlElement(XElement element)
    {
        if (element.Parent is null && element.Attribute(RepeatXmlElementAttribute) is not null)
        {
            throw new FormatException("The XML root element cannot use payloadforge-repeat.");
        }

        ApplyDynamicElementNameIfPresent(element);

        foreach (var attribute in element.Attributes())
        {
            attribute.Value = _placeholderEngine.Resolve(attribute.Value).AsText();
        }

        foreach (var node in element.Nodes().ToList())
        {
            switch (node)
            {
                case XElement childElement:
                    if (TryGetXmlRepeatCount(childElement, out var repeatCount))
                    {
                        ExpandRepeatedXmlElement(childElement, repeatCount);
                    }
                    else
                    {
                        ResolveXmlElement(childElement);
                    }

                    break;
                case XText textNode when !string.IsNullOrWhiteSpace(textNode.Value):
                    textNode.Value = _placeholderEngine.Resolve(textNode.Value).AsText();
                    break;
                case XCData cdataSection:
                    cdataSection.Value = _placeholderEngine.Resolve(cdataSection.Value).AsText();
                    break;
            }
        }
    }

    private void ApplyDynamicElementNameIfPresent(XElement element)
    {
        var nameAttribute = element.Attribute(DynamicXmlElementNameAttribute);
        if (nameAttribute is null)
        {
            return;
        }

        var resolvedName = _placeholderEngine.Resolve(nameAttribute.Value).AsText();
        XmlConvert.VerifyName(resolvedName);

        element.Name = XName.Get(resolvedName, element.Name.NamespaceName);
        nameAttribute.Remove();
    }

    private bool TryGetXmlRepeatCount(XElement element, out int repeatCount)
    {
        repeatCount = 0;

        var repeatAttribute = element.Attribute(RepeatXmlElementAttribute);
        if (repeatAttribute is null)
        {
            return false;
        }

        var repeatRange = ParseRepeatRange(repeatAttribute.Value, "The payloadforge-repeat attribute");
        repeatCount = repeatRange.Next(_random);
        return true;
    }

    private void ExpandRepeatedXmlElement(XElement templateElement, int repeatCount)
    {
        for (var index = 0; index < repeatCount; index++)
        {
            var clone = new XElement(templateElement);
            clone.Attribute(RepeatXmlElementAttribute)?.Remove();
            ResolveXmlElement(clone);
            templateElement.AddBeforeSelf(clone);
        }

        templateElement.Remove();
    }

    private object? ResolveYamlValue(object? value)
    {
        return value switch
        {
            null => null,
            string text => _placeholderEngine.Resolve(text).Value,
            IDictionary dictionary => ResolveYamlDictionary(dictionary),
            IEnumerable enumerable => ResolveYamlSequence(enumerable),
            _ => value
        };
    }

    private Dictionary<string, object?> ResolveYamlDictionary(IDictionary dictionary)
    {
        var resolved = new Dictionary<string, object?>();
        foreach (DictionaryEntry entry in dictionary)
        {
            var key = entry.Key?.ToString() ?? string.Empty;
            resolved[_placeholderEngine.Resolve(key).AsText()] = ResolveYamlValue(entry.Value);
        }

        return resolved;
    }

    private List<object?> ResolveYamlSequence(IEnumerable sequence)
    {
        var items = sequence.Cast<object?>().ToList();
        if (TryGetYamlArrayTemplate(items, out var templateItem, out var repeatCount))
        {
            return CreateResolvedYamlSequence(templateItem, repeatCount);
        }

        var resolved = new List<object?>();
        foreach (var item in items)
        {
            resolved.Add(ResolveYamlValue(item));
        }

        return resolved;
    }

    private bool TryGetJsonArrayTemplate(JsonArray jsonArray, out JsonNode? templateNode, out int repeatCount)
    {
        templateNode = null;
        repeatCount = 0;

        if (jsonArray.Count == 0 ||
            jsonArray[0] is not JsonValue firstValue ||
            !firstValue.TryGetValue<string>(out var directiveText) ||
            !TryParseArrayDirective(directiveText, out var repeatRange))
        {
            return false;
        }

        if (jsonArray.Count != 2)
        {
            throw new FormatException(
                "Array directives require exactly two items: the directive and one template item.");
        }

        templateNode = jsonArray[1];
        repeatCount = repeatRange.Next(_random);
        return true;
    }

    private JsonArray CreateResolvedJsonArray(JsonNode? templateNode, int repeatCount)
    {
        var resolved = new JsonArray();
        for (var index = 0; index < repeatCount; index++)
        {
            resolved.Add(ResolveJsonNode(templateNode?.DeepClone()));
        }

        return resolved;
    }

    private bool TryGetYamlArrayTemplate(IReadOnlyList<object?> items, out object? templateItem, out int repeatCount)
    {
        templateItem = null;
        repeatCount = 0;

        if (items.Count == 0 ||
            items[0] is not string directiveText ||
            !TryParseArrayDirective(directiveText, out var repeatRange))
        {
            return false;
        }

        if (items.Count != 2)
        {
            throw new FormatException(
                "Array directives require exactly two items: the directive and one template item.");
        }

        templateItem = items[1];
        repeatCount = repeatRange.Next(_random);
        return true;
    }

    private List<object?> CreateResolvedYamlSequence(object? templateItem, int repeatCount)
    {
        var resolved = new List<object?>();
        for (var index = 0; index < repeatCount; index++)
        {
            resolved.Add(ResolveYamlValue(templateItem));
        }

        return resolved;
    }

    private static bool TryParseArrayDirective(string value, out RepeatRange repeatRange)
    {
        repeatRange = default;
        var trimmedValue = value.Trim();
        if (!trimmedValue.StartsWith(ArrayDirectivePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!trimmedValue.EndsWith(DirectiveSuffix, StringComparison.Ordinal))
        {
            throw new FormatException("Array directives must end with '}}'.");
        }

        var rangeText = trimmedValue[ArrayDirectivePrefix.Length..^DirectiveSuffix.Length];
        repeatRange = ParseRepeatRange(rangeText, "The array directive");
        return true;
    }

    private static RepeatRange ParseRepeatRange(string value, string sourceDescription)
    {
        var parts = value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 2)
        {
            throw new FormatException($"{sourceDescription} expects 'count' or 'min,max'.");
        }

        var min = int.Parse(parts[0], CultureInfo.InvariantCulture);
        var max = parts.Length == 2
            ? int.Parse(parts[1], CultureInfo.InvariantCulture)
            : min;

        if (min < 0 || max < 0)
        {
            throw new FormatException($"{sourceDescription} requires non-negative values.");
        }

        if (min > max)
        {
            throw new FormatException($"{sourceDescription} requires min to be less than or equal to max.");
        }

        return new RepeatRange(min, max);
    }

    private readonly record struct RepeatRange(int Min, int Max)
    {
        public int Next(Random random) => random.Next(Min, Max + 1);
    }
}
