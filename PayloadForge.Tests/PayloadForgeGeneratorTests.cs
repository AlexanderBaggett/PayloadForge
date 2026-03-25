using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using YamlDotNet.Serialization;

namespace PayloadForge.Tests;

public sealed class PayloadForgeGeneratorTests
{
    private readonly PayloadForgeGenerator _generator = new(seed: 12345);

    [Fact]
    public void GenerateString_ReturnsRequestedNumberOfMatches()
    {
        var results = _generator.GenerateString(@"[A-Z]{3}-\d{4}", 5);

        Assert.Equal(5, results.Count);
        Assert.All(results, value => Assert.Matches(@"^[A-Z]{3}-\d{4}$", value));
    }

    [Fact]
    public void GenerateString_CanGenerateGuidValuesFromRegex()
    {
        const string guidPattern =
            @"[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}";

        var results = _generator.GenerateString(guidPattern, 5);

        Assert.Equal(5, results.Count);
        Assert.All(results, value =>
        {
            Assert.Matches($"^{guidPattern}$", value);
            Assert.True(Guid.TryParse(value, out _));
        });
    }

    [Fact]
    public void GenerateJson_ResolvesTemplatePlaceholdersAndPreservesScalarTypes()
    {
        string[] validStatuses = ["Pending", "Active", "Suspended"];
        JsonValueKind[] booleanKinds = [JsonValueKind.True, JsonValueKind.False];

        const string template = """
            {
              "id": "{{regex:[A-Z]{3}-\\d{4}}}",
              "email": "{{faker:internet.email}}",
              "zip": "{{regex:\\d{5}}}",
              "status": "{{oneof:Pending,Active,Suspended}}",
              "age": "{{int:18,90}}",
              "balance": "{{decimal:10.5,99.5,2}}",
              "isActive": "{{bool}}"
            }
            """;

        var payload = Assert.Single(_generator.GenerateJson(template, 1));

        using var jsonDocument = JsonDocument.Parse(payload);
        var root = jsonDocument.RootElement;

        var id = root.GetProperty("id").GetString();
        var zip = root.GetProperty("zip").GetString();
        var email = root.GetProperty("email").GetString();
        var status = root.GetProperty("status").GetString();

        Assert.Matches(@"^[A-Z]{3}-\d{4}$", id);
        Assert.Matches(@"^\d{5}$", zip);
        Assert.NotNull(email);
        Assert.Contains('@', email);
        Assert.Contains(status, validStatuses);
        Assert.Equal(JsonValueKind.Number, root.GetProperty("age").ValueKind);
        Assert.InRange(root.GetProperty("age").GetInt32(), 18, 90);
        Assert.Equal(JsonValueKind.Number, root.GetProperty("balance").ValueKind);
        Assert.InRange(root.GetProperty("balance").GetDecimal(), 10.5m, 99.5m);
        Assert.Contains(root.GetProperty("isActive").ValueKind, booleanKinds);
    }

    [Fact]
    public void GenerateJson_CanResolveDynamicPropertyNames()
    {
        string[] validPropertyNames = ["customerId", "accountId"];

        const string template = """
            {
              "{{oneof:customerId,accountId}}": "{{regex:[A-Z]{2}-\\d{2}}}",
              "status": "ok"
            }
            """;

        var payload = Assert.Single(_generator.GenerateJson(template, 1));

        using var jsonDocument = JsonDocument.Parse(payload);
        var root = jsonDocument.RootElement;
        var propertyNames = root.EnumerateObject().Select(property => property.Name).ToArray();
        var dynamicPropertyName = Assert.Single(propertyNames, name => name != "status");

        Assert.Contains(dynamicPropertyName, validPropertyNames);
        Assert.DoesNotContain("{{oneof:customerId,accountId}}", propertyNames);
        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.Matches(@"^[A-Z]{2}-\d{2}$", root.GetProperty(dynamicPropertyName).GetString());
    }

    [Fact]
    public void GenerateJson_CanResolveNullablePlaceholders()
    {
        string[] validStatuses = ["Pending", "Active"];
        JsonValueKind[] booleanKinds = [JsonValueKind.True, JsonValueKind.False];
        var generator = new PayloadForgeGenerator(seed: 2026);

        const string template = """
            {
              "optionalStatus": "{{oneof?:Pending,Active}}",
              "optionalAge": "{{int?:18,90}}",
              "optionalScore": "{{decimal?:0,100,2}}",
              "optionalFlag": "{{bool?}}"
            }
            """;

        var payloads = generator.GenerateJson(template, 20);
        var sawNullStatus = false;
        var sawValueStatus = false;
        var sawNullAge = false;
        var sawValueAge = false;
        var sawNullScore = false;
        var sawValueScore = false;
        var sawNullFlag = false;
        var sawValueFlag = false;

        foreach (var payload in payloads)
        {
            using var jsonDocument = JsonDocument.Parse(payload);
            var root = jsonDocument.RootElement;

            var status = root.GetProperty("optionalStatus");
            if (status.ValueKind is JsonValueKind.Null)
            {
                sawNullStatus = true;
            }
            else
            {
                sawValueStatus = true;
                Assert.Contains(status.GetString(), validStatuses);
            }

            var age = root.GetProperty("optionalAge");
            if (age.ValueKind is JsonValueKind.Null)
            {
                sawNullAge = true;
            }
            else
            {
                sawValueAge = true;
                Assert.InRange(age.GetInt32(), 18, 90);
            }

            var score = root.GetProperty("optionalScore");
            if (score.ValueKind is JsonValueKind.Null)
            {
                sawNullScore = true;
            }
            else
            {
                sawValueScore = true;
                Assert.InRange(score.GetDecimal(), 0m, 100m);
            }

            var flag = root.GetProperty("optionalFlag");
            if (flag.ValueKind is JsonValueKind.Null)
            {
                sawNullFlag = true;
            }
            else
            {
                sawValueFlag = true;
                Assert.Contains(flag.ValueKind, booleanKinds);
            }
        }

        Assert.True(sawNullStatus && sawValueStatus);
        Assert.True(sawNullAge && sawValueAge);
        Assert.True(sawNullScore && sawValueScore);
        Assert.True(sawNullFlag && sawValueFlag);
    }

    [Fact]
    public void GenerateJson_CanExpandOptInArrayTemplates()
    {
        string[] validUserKinds = ["internal", "external"];
        string[] validRoleValues = ["Admin", "User", "Auditor"];
        var generator = new PayloadForgeGenerator(seed: 77);

        const string template = """
            {
              "users": [
                "{{array:1,3}}",
                {
                  "kind": "{{oneof:internal,external}}",
                  "id": "{{guid}}",
                  "email": "{{email}}",
                  "roles": [
                    "{{array:0,2}}",
                    "{{oneof:Admin,User,Auditor}}"
                  ]
                }
              ],
              "status": "ok"
            }
            """;

        var payloads = generator.GenerateJson(template, 20);
        var distinctUserCounts = new HashSet<int>();
        var sawZeroRoles = false;

        foreach (var payload in payloads)
        {
            Assert.DoesNotContain("{{array:", payload);

            using var jsonDocument = JsonDocument.Parse(payload);
            var root = jsonDocument.RootElement;
            var users = root.GetProperty("users").EnumerateArray().ToArray();

            distinctUserCounts.Add(users.Length);
            Assert.InRange(users.Length, 1, 3);
            Assert.Equal("ok", root.GetProperty("status").GetString());

            foreach (var user in users)
            {
                Assert.Contains(user.GetProperty("kind").GetString(), validUserKinds);
                Assert.True(Guid.TryParse(user.GetProperty("id").GetString(), out _));

                var email = user.GetProperty("email").GetString();
                Assert.NotNull(email);
                Assert.Contains('@', email);

                var roles = user.GetProperty("roles").EnumerateArray().ToArray();
                Assert.InRange(roles.Length, 0, 2);
                if (roles.Length == 0)
                {
                    sawZeroRoles = true;
                }

                foreach (var role in roles)
                {
                    Assert.Contains(role.GetString(), validRoleValues);
                }
            }
        }

        Assert.True(distinctUserCounts.Count >= 2);
        Assert.True(sawZeroRoles);
    }

    [Fact]
    public void GenerateJson_CanResolveDeeplyNestedPayloads()
    {
        string[] validRegions = ["us-east", "us-west", "eu-central"];
        string[] validContextKeys = ["traceId", "correlationId"];
        string[] validAddressTypes = ["Billing", "Shipping"];
        string[] validCountries = ["US", "CA"];
        string[] validChannelKeys = ["email", "sms", "push", "webhook"];
        string[] validRuleKeys = ["goldTier", "silverTier"];
        JsonValueKind[] booleanKinds = [JsonValueKind.True, JsonValueKind.False];

        const string template = """
            {
              "request": {
                "id": "{{guid}}",
                "region": "{{oneof:us-east,us-west,eu-central}}",
                "context": {
                  "{{oneof:traceId,correlationId}}": "{{regex:[A-F0-9]{8}}}",
                  "attempt": "{{int:1,3}}",
                  "isReplay": "{{bool}}"
                },
                "customer": {
                  "customerId": "{{regex:CUST-\\d{6}}}",
                  "profile": {
                    "email": "{{email}}",
                    "age": "{{int:18,90}}",
                    "score": "{{decimal:0,100,2}}"
                  },
                  "addresses": [
                    {
                      "type": "{{oneof:Billing,Shipping}}",
                      "postalCode": "{{regex:\\d{5}}}",
                      "country": "{{oneof:US,CA}}"
                    },
                    {
                      "type": "{{oneof:Billing,Shipping}}",
                      "postalCode": "{{regex:\\d{5}}}",
                      "country": "{{oneof:US,CA}}"
                    }
                  ]
                },
                "channels": [
                  {
                    "{{oneof:email,sms}}": {
                      "enabled": "{{bool}}",
                      "priority": "{{int:1,5}}"
                    }
                  },
                  {
                    "{{oneof:push,webhook}}": {
                      "enabled": "{{bool}}",
                      "priority": "{{int:1,5}}"
                    }
                  }
                ],
                "rules": {
                  "{{oneof:goldTier,silverTier}}": {
                    "maxRetries": "{{int:0,10}}",
                    "backoff": "{{decimal:0.5,5.0,1}}"
                  }
                }
              }
            }
            """;

        var payload = Assert.Single(_generator.GenerateJson(template, 1));

        using var jsonDocument = JsonDocument.Parse(payload);
        var request = jsonDocument.RootElement.GetProperty("request");

        Assert.True(Guid.TryParse(request.GetProperty("id").GetString(), out _));
        Assert.Contains(request.GetProperty("region").GetString(), validRegions);

        var context = request.GetProperty("context");
        var contextPropertyNames = context.EnumerateObject().Select(property => property.Name).ToArray();
        var dynamicContextKey = Assert.Single(contextPropertyNames, key => key is not "attempt" and not "isReplay");
        Assert.Contains(dynamicContextKey, validContextKeys);
        Assert.Matches(@"^[A-F0-9]{8}$", context.GetProperty(dynamicContextKey).GetString());
        Assert.InRange(context.GetProperty("attempt").GetInt32(), 1, 3);
        Assert.Contains(context.GetProperty("isReplay").ValueKind, booleanKinds);

        var customer = request.GetProperty("customer");
        Assert.Matches(@"^CUST-\d{6}$", customer.GetProperty("customerId").GetString());

        var profile = customer.GetProperty("profile");
        var email = profile.GetProperty("email").GetString();
        Assert.NotNull(email);
        Assert.Contains('@', email);
        Assert.InRange(profile.GetProperty("age").GetInt32(), 18, 90);
        Assert.InRange(profile.GetProperty("score").GetDecimal(), 0m, 100m);

        var addresses = customer.GetProperty("addresses").EnumerateArray().ToArray();
        Assert.Equal(2, addresses.Length);
        foreach (var address in addresses)
        {
            Assert.Contains(address.GetProperty("type").GetString(), validAddressTypes);
            Assert.Matches(@"^\d{5}$", address.GetProperty("postalCode").GetString());
            Assert.Contains(address.GetProperty("country").GetString(), validCountries);
        }

        var channels = request.GetProperty("channels").EnumerateArray().ToArray();
        Assert.Equal(2, channels.Length);
        foreach (var channel in channels)
        {
            var property = Assert.Single(channel.EnumerateObject());
            Assert.Contains(property.Name, validChannelKeys);
            Assert.Contains(property.Value.GetProperty("enabled").ValueKind, booleanKinds);
            Assert.InRange(property.Value.GetProperty("priority").GetInt32(), 1, 5);
        }

        var rules = request.GetProperty("rules");
        var rule = Assert.Single(rules.EnumerateObject());
        Assert.Contains(rule.Name, validRuleKeys);
        Assert.InRange(rule.Value.GetProperty("maxRetries").GetInt32(), 0, 10);
        Assert.InRange(rule.Value.GetProperty("backoff").GetDecimal(), 0.5m, 5.0m);
    }

    [Fact]
    public void GenerateXml_ResolvesElementAndAttributePlaceholders()
    {
        string[] booleanValues = ["true", "false"];
        string[] validStatuses = ["Pending", "Active"];

        const string template = """
            <user id="{{regex:[A-Z]{2}-\d{2}}}" active="{{bool}}">
              <status>{{oneof:Pending,Active}}</status>
              <age>{{int:18,90}}</age>
            </user>
            """;

        var payload = Assert.Single(_generator.GenerateXml(template, 1));
        var document = XDocument.Parse(payload);
        var root = Assert.IsType<XElement>(document.Root);
        var id = root.Attribute("id")?.Value;
        var active = root.Attribute("active")?.Value;
        var status = root.Element("status")?.Value;

        Assert.Matches(@"^[A-Z]{2}-\d{2}$", id);
        Assert.Contains(active, booleanValues);
        Assert.Contains(status, validStatuses);
        Assert.InRange(int.Parse(root.Element("age")?.Value ?? "0", CultureInfo.InvariantCulture), 18, 90);
    }

    [Fact]
    public void GenerateXml_CanResolveDeeplyNestedPayloads()
    {
        string[] validEnvironments = ["qa", "staging", "prod"];
        string[] validRouteNames = ["PrimaryRoute", "SecondaryRoute"];
        string[] validRegions = ["US", "EU", "APAC"];
        string[] validBooleanValues = ["true", "false"];
        string[] validAddressTypes = ["Billing", "Shipping"];
        string[] validCountries = ["US", "CA"];
        string[] validEventNames = ["CreatedEvent", "UpdatedEvent"];

        const string template = """
            <Envelope environment="{{oneof:qa,staging,prod}}" requestId="{{guid}}">
              <Header>
                <Routing>
                  <Node payloadforge-name="{{oneof:PrimaryRoute,SecondaryRoute}}" code="{{regex:[A-Z]{3}-\d{2}}}">
                    <Region>{{oneof:US,EU,APAC}}</Region>
                    <Attempt>{{int:1,5}}</Attempt>
                  </Node>
                </Routing>
                <Security>
                  <Token>{{regex:[A-F0-9]{16}}}</Token>
                  <Flags replay="{{bool}}" priority="{{int:1,9}}" />
                </Security>
              </Header>
              <Body>
                <Customer id="{{regex:CUST-\d{6}}}">
                  <Profile>
                    <Email>{{email}}</Email>
                    <Age>{{int:18,90}}</Age>
                    <Score>{{decimal:0,100,2}}</Score>
                  </Profile>
                  <Addresses>
                    <Address type="{{oneof:Billing,Shipping}}">
                      <PostalCode>{{regex:\d{5}}}</PostalCode>
                      <Country>{{oneof:US,CA}}</Country>
                    </Address>
                    <Address type="{{oneof:Billing,Shipping}}">
                      <PostalCode>{{regex:\d{5}}}</PostalCode>
                      <Country>{{oneof:US,CA}}</Country>
                    </Address>
                  </Addresses>
                </Customer>
                <Events>
                  <Event payloadforge-name="{{oneof:CreatedEvent,UpdatedEvent}}" timestamp="{{regex:2026-03-\d{2}T\d{2}:\d{2}:\d{2}Z}}">
                    <![CDATA[{{regex:[A-Z0-9]{10}}}]]>
                  </Event>
                </Events>
              </Body>
            </Envelope>
            """;

        var payload = Assert.Single(_generator.GenerateXml(template, 1));
        var document = XDocument.Parse(payload, LoadOptions.PreserveWhitespace);
        var envelope = Assert.IsType<XElement>(document.Root);

        Assert.Equal("Envelope", envelope.Name.LocalName);
        Assert.Contains(envelope.Attribute("environment")?.Value, validEnvironments);
        Assert.True(Guid.TryParse(envelope.Attribute("requestId")?.Value, out _));

        var routing = envelope.Element("Header")?.Element("Routing");
        Assert.NotNull(routing);
        var route = Assert.Single(routing.Elements());
        Assert.Contains(route.Name.LocalName, validRouteNames);
        Assert.Null(route.Attribute("payloadforge-name"));
        Assert.Matches(@"^[A-Z]{3}-\d{2}$", route.Attribute("code")?.Value);
        Assert.Contains(route.Element("Region")?.Value, validRegions);
        Assert.InRange(int.Parse(route.Element("Attempt")?.Value ?? "0", CultureInfo.InvariantCulture), 1, 5);

        var security = envelope.Element("Header")?.Element("Security");
        Assert.NotNull(security);
        Assert.Matches(@"^[A-F0-9]{16}$", security.Element("Token")?.Value);
        var flags = security.Element("Flags");
        Assert.NotNull(flags);
        Assert.Contains(flags.Attribute("replay")?.Value, validBooleanValues);
        Assert.InRange(int.Parse(flags.Attribute("priority")?.Value ?? "0", CultureInfo.InvariantCulture), 1, 9);

        var customer = envelope.Element("Body")?.Element("Customer");
        Assert.NotNull(customer);
        Assert.Matches(@"^CUST-\d{6}$", customer.Attribute("id")?.Value);

        var profile = customer.Element("Profile");
        Assert.NotNull(profile);
        var email = profile.Element("Email")?.Value;
        Assert.NotNull(email);
        Assert.Contains('@', email);
        Assert.InRange(int.Parse(profile.Element("Age")?.Value ?? "0", CultureInfo.InvariantCulture), 18, 90);
        Assert.InRange(decimal.Parse(profile.Element("Score")?.Value ?? "0", CultureInfo.InvariantCulture), 0m, 100m);

        var addresses = customer.Element("Addresses")?.Elements("Address").ToArray();
        Assert.NotNull(addresses);
        Assert.Equal(2, addresses.Length);
        foreach (var address in addresses)
        {
            Assert.Contains(address.Attribute("type")?.Value, validAddressTypes);
            Assert.Matches(@"^\d{5}$", address.Element("PostalCode")?.Value);
            Assert.Contains(address.Element("Country")?.Value, validCountries);
        }

        var events = envelope.Element("Body")?.Element("Events");
        Assert.NotNull(events);
        var eventElement = Assert.Single(events.Elements());
        Assert.Contains(eventElement.Name.LocalName, validEventNames);
        Assert.Null(eventElement.Attribute("payloadforge-name"));
        Assert.Matches(@"^2026-03-\d{2}T\d{2}:\d{2}:\d{2}Z$", eventElement.Attribute("timestamp")?.Value);
        Assert.Matches(@"^[A-Z0-9]{10}$", eventElement.Value.Trim());
    }

    [Fact]
    public void GenerateXml_CanExpandOptInRepeatedElements()
    {
        string[] validKinds = ["internal", "external"];
        string[] validTags = ["gold", "silver", "bronze"];
        var generator = new PayloadForgeGenerator(seed: 77);

        const string template = """
            <root>
              <users>
                <user payloadforge-repeat="1,3" kind="{{oneof:internal,external}}">
                  <id>{{guid}}</id>
                  <email>{{email}}</email>
                  <tags>
                    <tag payloadforge-repeat="0,2">{{oneof:gold,silver,bronze}}</tag>
                  </tags>
                </user>
              </users>
              <status>ok</status>
            </root>
            """;

        var payloads = generator.GenerateXml(template, 20);
        var distinctUserCounts = new HashSet<int>();
        var sawZeroTags = false;

        foreach (var payload in payloads)
        {
            Assert.DoesNotContain("payloadforge-repeat", payload);

            var document = XDocument.Parse(payload);
            var root = Assert.IsType<XElement>(document.Root);
            Assert.Equal("ok", root.Element("status")?.Value);

            var users = root.Element("users")?.Elements("user").ToArray();
            Assert.NotNull(users);
            distinctUserCounts.Add(users.Length);
            Assert.InRange(users.Length, 1, 3);

            foreach (var user in users)
            {
                Assert.Null(user.Attribute("payloadforge-repeat"));
                Assert.Contains(user.Attribute("kind")?.Value, validKinds);
                Assert.True(Guid.TryParse(user.Element("id")?.Value, out _));

                var email = user.Element("email")?.Value;
                Assert.NotNull(email);
                Assert.Contains('@', email);

                var tags = user.Element("tags")?.Elements("tag").ToArray();
                Assert.NotNull(tags);
                Assert.InRange(tags.Length, 0, 2);
                if (tags.Length == 0)
                {
                    sawZeroTags = true;
                }

                foreach (var tag in tags)
                {
                    Assert.Null(tag.Attribute("payloadforge-repeat"));
                    Assert.Contains(tag.Value, validTags);
                }
            }
        }

        Assert.True(distinctUserCounts.Count >= 2);
        Assert.True(sawZeroTags);
    }

    [Fact]
    public void GenerateXml_CanResolveDynamicElementNames()
    {
        string[] validElementNames = ["customerId", "accountId"];

        const string template = """
            <root>
              <node payloadforge-name="{{oneof:customerId,accountId}}">{{regex:[A-Z]{2}-\d{2}}}</node>
            </root>
            """;

        var payload = Assert.Single(_generator.GenerateXml(template, 1));
        var document = XDocument.Parse(payload);
        var root = Assert.IsType<XElement>(document.Root);
        var dynamicElement = Assert.Single(root.Elements());

        Assert.Contains(dynamicElement.Name.LocalName, validElementNames);
        Assert.Null(dynamicElement.Attribute("payloadforge-name"));
        Assert.Matches(@"^[A-Z]{2}-\d{2}$", dynamicElement.Value);
    }

    [Fact]
    public void GenerateYaml_ResolvesTemplatePlaceholdersIntoValidYaml()
    {
        string[] validStatuses = ["Pending", "Active"];

        const string template = """
            id: '{{regex:[A-Z]{2}-\d{3}}}'
            email: '{{email}}'
            status: '{{oneof:Pending,Active}}'
            age: '{{int:18,90}}'
            balance: '{{decimal:10.5,99.5,2}}'
            """;

        var payload = Assert.Single(_generator.GenerateYaml(template, 1));
        var yaml = new DeserializerBuilder().Build().Deserialize<Dictionary<string, object?>>(payload);
        var email = yaml["email"]?.ToString();
        var status = yaml["status"]?.ToString();

        Assert.Matches(@"^[A-Z]{2}-\d{3}$", yaml["id"]?.ToString());
        Assert.NotNull(email);
        Assert.Contains('@', email);
        Assert.Contains(status, validStatuses);
        Assert.InRange(Convert.ToInt32(yaml["age"], CultureInfo.InvariantCulture), 18, 90);
        Assert.InRange(Convert.ToDecimal(yaml["balance"], CultureInfo.InvariantCulture), 10.5m, 99.5m);
    }

    [Fact]
    public void GenerateYaml_CanResolveNullablePlaceholders()
    {
        string[] validStatuses = ["Pending", "Active"];
        string[] validBooleanStrings = ["true", "false", "True", "False"];
        var generator = new PayloadForgeGenerator(seed: 2026);

        const string template = """
            status: '{{oneof?:Pending,Active}}'
            age: '{{int?:18,90}}'
            score: '{{decimal?:0,100,2}}'
            isActive: '{{bool?}}'
            """;

        var payloads = generator.GenerateYaml(template, 20);
        var sawNullStatus = false;
        var sawValueStatus = false;
        var sawNullAge = false;
        var sawValueAge = false;
        var sawNullScore = false;
        var sawValueScore = false;
        var sawNullFlag = false;
        var sawValueFlag = false;

        foreach (var payload in payloads)
        {
            var yaml = new DeserializerBuilder().Build().Deserialize<Dictionary<string, object?>>(payload);

            if (yaml["status"] is null)
            {
                sawNullStatus = true;
            }
            else
            {
                sawValueStatus = true;
                Assert.Contains(yaml["status"]?.ToString(), validStatuses);
            }

            if (yaml["age"] is null)
            {
                sawNullAge = true;
            }
            else
            {
                sawValueAge = true;
                Assert.InRange(Convert.ToInt32(yaml["age"], CultureInfo.InvariantCulture), 18, 90);
            }

            if (yaml["score"] is null)
            {
                sawNullScore = true;
            }
            else
            {
                sawValueScore = true;
                Assert.InRange(Convert.ToDecimal(yaml["score"], CultureInfo.InvariantCulture), 0m, 100m);
            }

            if (yaml["isActive"] is null)
            {
                sawNullFlag = true;
            }
            else
            {
                sawValueFlag = true;
                Assert.Contains(yaml["isActive"]?.ToString(), validBooleanStrings);
            }
        }

        Assert.True(sawNullStatus && sawValueStatus);
        Assert.True(sawNullAge && sawValueAge);
        Assert.True(sawNullScore && sawValueScore);
        Assert.True(sawNullFlag && sawValueFlag);
    }

    [Fact]
    public void GenerateYaml_CanExpandOptInSequenceTemplates()
    {
        string[] validKinds = ["internal", "external"];
        string[] validTags = ["gold", "silver", "bronze"];
        var generator = new PayloadForgeGenerator(seed: 77);

        const string template = """
            users:
              - '{{array:1,3}}'
              - kind: '{{oneof:internal,external}}'
                id: '{{guid}}'
                email: '{{email}}'
                tags:
                  - '{{array:0,2}}'
                  - '{{oneof:gold,silver,bronze}}'
            status: ok
            """;

        var payloads = generator.GenerateYaml(template, 20);
        var distinctUserCounts = new HashSet<int>();
        var sawZeroTags = false;

        foreach (var payload in payloads)
        {
            Assert.DoesNotContain("{{array:", payload);

            var yaml = new DeserializerBuilder().Build().Deserialize<Dictionary<object, object?>>(payload);
            var users = Assert.IsAssignableFrom<IEnumerable<object?>>(yaml["users"]).ToArray();

            distinctUserCounts.Add(users.Length);
            Assert.InRange(users.Length, 1, 3);
            Assert.Equal("ok", yaml["status"]?.ToString());

            foreach (var userValue in users)
            {
                var user = Assert.IsType<Dictionary<object, object?>>(userValue);
                Assert.Contains(user["kind"]?.ToString(), validKinds);
                Assert.True(Guid.TryParse(user["id"]?.ToString(), out _));

                var email = user["email"]?.ToString();
                Assert.NotNull(email);
                Assert.Contains('@', email);

                var tags = Assert.IsAssignableFrom<IEnumerable<object?>>(user["tags"]).ToArray();
                Assert.InRange(tags.Length, 0, 2);
                if (tags.Length == 0)
                {
                    sawZeroTags = true;
                }

                foreach (var tag in tags)
                {
                    Assert.Contains(tag?.ToString(), validTags);
                }
            }
        }

        Assert.True(distinctUserCounts.Count >= 2);
        Assert.True(sawZeroTags);
    }

    [Fact]
    public void GenerateYaml_CanResolveDynamicPropertyNames()
    {
        string[] validPropertyNames = ["customerId", "accountId"];

        const string template = """
            '{{oneof:customerId,accountId}}': '{{regex:[A-Z]{2}-\d{2}}}'
            status: ok
            """;

        var payload = Assert.Single(_generator.GenerateYaml(template, 1));
        var yaml = new DeserializerBuilder().Build().Deserialize<Dictionary<string, object?>>(payload);
        var dynamicPropertyName = Assert.Single(yaml.Keys, key => key != "status");

        Assert.Contains(dynamicPropertyName, validPropertyNames);
        Assert.DoesNotContain("{{oneof:customerId,accountId}}", yaml.Keys);
        Assert.Equal("ok", yaml["status"]?.ToString());
        Assert.Matches(@"^[A-Z]{2}-\d{2}$", yaml[dynamicPropertyName]?.ToString());
    }

    [Fact]
    public void GenerateYaml_ResolvesNestedSequencesAndObjects()
    {
        const string template = """
            user:
              id: '{{regex:[A-Z]{2}-\d{3}}}'
              flags:
                - '{{bool}}'
                - '{{bool}}'
              tags:
                - '{{oneof:alpha,beta}}'
                - '{{oneof:gamma,delta}}'
            """;

        var payload = Assert.Single(_generator.GenerateYaml(template, 1));
        var yaml = new DeserializerBuilder().Build().Deserialize<Dictionary<object, object?>>(payload);
        var user = Assert.IsType<Dictionary<object, object?>>(yaml["user"]);
        var flags = Assert.IsAssignableFrom<IEnumerable<object?>>(user["flags"]).ToArray();
        var tags = Assert.IsAssignableFrom<IEnumerable<object?>>(user["tags"]).ToArray();

        Assert.Matches(@"^[A-Z]{2}-\d{3}$", user["id"]?.ToString());
        Assert.Equal(2, flags.Length);
        Assert.All(flags, flag => Assert.Contains(flag?.ToString(), new[] { "true", "false" }));
        Assert.Equal(2, tags.Length);
        Assert.Contains(tags[0]?.ToString(), new[] { "alpha", "beta" });
        Assert.Contains(tags[1]?.ToString(), new[] { "gamma", "delta" });
    }
}
