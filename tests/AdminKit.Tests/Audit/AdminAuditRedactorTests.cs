using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AdminKit.Audit;

namespace AdminKit.Tests.Audit;

public sealed class AdminAuditRedactorTests
{
    [Fact]
    public void Null_stays_null()
    {
        Assert.Null(AdminAuditRedactor.ToJson(null, out var error));
        Assert.Null(error);
    }

    [Fact]
    public void Attribute_on_a_property_and_a_field_redacts_without_calling_the_getter()
    {
        var json = Parse(new Marked { Name = "visible", Field = "hidden field" });

        Assert.Equal("visible", (string?)json["Name"]);
        Assert.Equal("***", (string?)json["Hidden"]);
        Assert.Equal("***", (string?)json["Field"]);
    }

    public static TheoryData<string> SecretNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in AdminAuditRedactor.SecretNames)
        {
            data.Add(name);
            data.Add(name.ToUpperInvariant());
            data.Add("my_" + name + "_value");
            data.Add("my-" + name);
            data.Add("New" + char.ToUpperInvariant(name[0]) + name[1..]);
        }

        // Normalization removes "_", "-" and spaces, so split forms of the list match too.
        data.Add("api_key");
        data.Add("private-key");
        data.Add("Connection String");
        data.Add("TotpSecret");
        data.Add("PasswordHash");
        data.Add("db_pwd");
        data.Add("Pin");
        data.Add("UserPin");
        data.Add("pin_code");
        data.Add("AWS_ACCESS_KEY");
        return data;
    }

    [Theory]
    [MemberData(nameof(SecretNames))]
    public void Secret_names_are_redacted_as_dictionary_keys_at_any_level(string name)
    {
        var json = Parse(new Dictionary<string, object>
        {
            [name] = "s3cr3t",
            ["nested"] = new Dictionary<string, object> { [name] = 7 },
            ["items"] = new[] { new Dictionary<string, object> { [name] = new { Deep = "x" } } },
        });

        Assert.Equal("***", (string?)json[name]);
        Assert.Equal("***", (string?)json["nested"]![name]);
        Assert.Equal("***", (string?)json["items"]![0]![name]);
        Assert.DoesNotContain("s3cr3t", json.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Secret_names_are_redacted_as_properties_and_neutral_names_stay()
    {
        var json = Parse(new { Email = "a@example.com", ApiKey = "k", Inner = new { refresh_token = "t", Count = 2 } });

        Assert.Equal("a@example.com", (string?)json["Email"]);
        Assert.Equal("***", (string?)json["ApiKey"]);
        Assert.Equal("***", (string?)json["Inner"]!["refresh_token"]);
        Assert.Equal(2, (int?)json["Inner"]!["Count"]);
    }

    [Theory]
    [InlineData("Shipping")]
    [InlineData("Mapping")]
    [InlineData("PinnedAt")]
    [InlineData("Key")]
    [InlineData("PrimaryKey")]
    [InlineData("Email")]
    public void Neutral_names_are_not_redacted(string name)
    {
        Assert.False(AdminAuditRedactor.IsSecretName(name));
    }

    [Fact]
    public void A_secret_member_with_a_neutral_json_name_is_redacted_without_calling_the_getter()
    {
        var json = Parse(new Renamed { Label = "visible" });

        Assert.Equal("***", (string?)json["p"]);
        Assert.Equal("visible", (string?)json["label_text"]);
    }

    [Fact]
    public void String_values_are_not_scanned()
    {
        Assert.Equal("password=hunter2", (string?)Parse(new { Note = "password=hunter2" })["Note"]);
    }

    [Fact]
    public void Bytes_are_written_as_a_marker()
    {
        var json = Parse(new { Data = new byte[] { 1, 2 }, Memory = new ReadOnlyMemory<byte>([3]), Writable = new Memory<byte>([4]) });

        Assert.Equal("[bytes]", (string?)json["Data"]);
        Assert.Equal("[bytes]", (string?)json["Memory"]);
        Assert.Equal("[bytes]", (string?)json["Writable"]);
    }

    [Fact]
    public void Enums_are_written_as_strings()
    {
        Assert.Equal("Failed", (string?)Parse(new { Outcome = AdminAuditOutcome.Failed })["Outcome"]);
    }

    [Fact]
    public void Nodes_deeper_than_eight_become_a_marker()
    {
        var json = Parse(new { L2 = new { L3 = new { L4 = new { L5 = new { L6 = new { L7 = new { L8 = new { L9 = "deep" }, Value = 8 } } } } } } });

        var level7 = json["L2"]!["L3"]!["L4"]!["L5"]!["L6"]!["L7"]!;
        Assert.Equal(8, (int?)level7["Value"]);
        Assert.Equal("[depth]", (string?)level7["L8"]!["L9"]);
    }

    [Fact]
    public void A_cycle_is_ignored()
    {
        var node = new Node { Name = "a" };
        node.Next = node;

        var json = Parse(node);

        Assert.Equal("a", (string?)json["Name"]);
        Assert.Null(json["Next"]);
    }

    [Fact]
    public void A_value_larger_than_16_KB_is_replaced_by_its_size()
    {
        var json = Parse(new { Text = new string('x', AdminAuditRedactor.MaxBytes) });

        Assert.True((bool?)json["_truncated"]);
        Assert.True((int?)json["bytes"] > AdminAuditRedactor.MaxBytes);
        Assert.Equal(2, json.Count);
    }

    [Fact]
    public void A_getter_that_throws_gives_the_type_name_only()
    {
        var text = AdminAuditRedactor.ToJson(new Throwing(), out var error);

        Assert.IsType<InvalidOperationException>(error);
        Assert.Equal("{\"_error\":\"InvalidOperationException\"}", text);
        Assert.DoesNotContain("customer data", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_name_list_is_the_planned_list()
    {
        Assert.Equal(
            ["password", "passwd", "passphrase", "pwd", "jwt", "secret", "token", "apikey", "privatekey", "accesskey", "signingkey", "encryptionkey",
                "hash", "salt", "otp", "recovery", "credential", "connectionstring", "authorization", "cookie", "nonce", "pincode"],
            AdminAuditRedactor.SecretNames);
        Assert.Equal(["pin"], AdminAuditRedactor.SecretSuffixes);
    }

    private static JsonObject Parse(object value) =>
        JsonNode.Parse(AdminAuditRedactor.ToJson(value, out _)!)!.AsObject();

    private sealed class Marked
    {
        private readonly string _hidden = "hidden value";

        public required string Name { get; init; }

        [AdminAuditRedact]
        public string Hidden => throw new InvalidOperationException($"The getter of a redacted member must not run ({_hidden.Length}).");

        [AdminAuditRedact]
        public string? Field;
    }

    private sealed class Renamed
    {
        private readonly string _password = "hunter2";

        [JsonPropertyName("p")]
        public string Password => throw new InvalidOperationException($"The getter of a secret member must not run ({_password.Length}).");

        [JsonPropertyName("label_text")]
        public required string Label { get; init; }
    }

    private sealed class Node
    {
        public required string Name { get; init; }

        public Node? Next { get; set; }
    }

    private sealed class Throwing
    {
        private readonly string _data = "customer data";

        public string Value => throw new InvalidOperationException(_data);
    }
}
