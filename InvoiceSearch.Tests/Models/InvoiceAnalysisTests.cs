using System.Text.Json;
using InvoiceSearch.Models;

namespace InvoiceSearch.Tests.Models;

public class InvoiceAnalysisTests
{
    [Fact]
    public void WhenDeserializingInvoiceJsonThenAllPropertiesAreParsed()
    {
        var json = """{"isInvoice": true, "amount": 123.45, "invoiceDate": "2024-01-15", "issuer": "ACME GmbH"}""";

        var result = JsonSerializer.Deserialize<InvoiceAnalysis>(json);

        Assert.NotNull(result);
        Assert.True(result.IsInvoice);
        Assert.Equal(123.45m, result.Amount);
        Assert.Equal("2024-01-15", result.InvoiceDate);
        Assert.Equal("ACME GmbH", result.Issuer);
    }

    [Fact]
    public void WhenDeserializingNonInvoiceJsonThenNullablePropertiesAreNull()
    {
        var json = """{"isInvoice": false, "amount": null, "invoiceDate": null, "issuer": null}""";

        var result = JsonSerializer.Deserialize<InvoiceAnalysis>(json);

        Assert.NotNull(result);
        Assert.False(result.IsInvoice);
        Assert.Null(result.Amount);
        Assert.Null(result.InvoiceDate);
        Assert.Null(result.Issuer);
    }

    [Fact]
    public void WhenSerializingThenJsonPropertyNamesAreUsed()
    {
        var analysis = new InvoiceAnalysis(true, 99.99m, "2024-12-01", "Test Corp");

        var json = JsonSerializer.Serialize(analysis);

        Assert.Contains("\"isInvoice\":true", json);
        Assert.Contains("\"amount\":99.99", json);
        Assert.Contains("\"invoiceDate\":\"2024-12-01\"", json);
        Assert.Contains("\"issuer\":\"Test Corp\"", json);
    }

    [Theory]
    [InlineData("\"RE-2024-0815\"", "RE-2024-0815")]
    [InlineData("4711", "4711")]
    [InlineData("\"  RE 1\\n\\t2 \"", "RE 1 2")]
    [InlineData("\"RE\\u202E-1\\u0007\"", "RE -1")]
    public void WhenModelReturnsInvoiceNumberThenItIsReadAndCleaned(string json, string expected)
    {
        var result = JsonSerializer.Deserialize<InvoiceAnalysis>($$"""{"isInvoice": true, "invoiceNumber": {{json}}}""");

        Assert.Equal(expected, result!.InvoiceNumber);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"\"")]
    [InlineData("\"   \"")]
    [InlineData("\"N/A\"")]
    [InlineData("\"null\"")]
    [InlineData("\"unbekannt\"")]
    [InlineData("\"---\"")]
    [InlineData("12.5")]
    [InlineData("true")]
    [InlineData("[\"RE-1\"]")]
    [InlineData("{\"value\": \"RE-1\"}")]
    public void WhenModelReturnsUnusableInvoiceNumberThenNumberIsNullAndRestIsKept(string json)
    {
        var result = JsonSerializer.Deserialize<InvoiceAnalysis>(
            $$"""{"isInvoice": true, "amount": 10, "invoiceNumber": {{json}}, "issuer": "ACME"}""");

        Assert.NotNull(result);
        Assert.Null(result.InvoiceNumber);
        Assert.Equal(10m, result.Amount);
        Assert.Equal("ACME", result.Issuer);
    }

    [Fact]
    public void WhenModelReturnsOverlongInvoiceNumberThenNumberIsNull()
    {
        var number = new string('A', LenientInvoiceNumberConverter.MaxLength + 1);

        var result = JsonSerializer.Deserialize<InvoiceAnalysis>($$"""{"isInvoice": true, "invoiceNumber": "{{number}}"}""");

        Assert.Null(result!.InvoiceNumber);
    }

    [Fact]
    public void WhenInvoiceNumberIsMissingThenNumberIsNull()
    {
        var result = JsonSerializer.Deserialize<InvoiceAnalysis>("""{"isInvoice": true, "amount": 1}""");

        Assert.Null(result!.InvoiceNumber);
    }

    [Fact]
    public void WhenTwoAnalysesHaveSameValuesThenTheyAreEqual()
    {
        var a = new InvoiceAnalysis(true, 100m, "2024-01-01", "Test");
        var b = new InvoiceAnalysis(true, 100m, "2024-01-01", "Test");

        Assert.Equal(a, b);
    }
}
