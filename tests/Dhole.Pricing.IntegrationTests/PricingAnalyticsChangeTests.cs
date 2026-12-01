using System.Text.Json;
using Dhole.Pricing.Persistence.Messaging;
using Microsoft.Extensions.Configuration;

namespace Dhole.Pricing.IntegrationTests;

[TestClass]
public sealed class PricingAnalyticsChangeTests
{
    [TestMethod]
    public void OnlyAllowlistedDirtyRecordMetadataIsPublished()
    {
        var id = Guid.NewGuid();
        foreach (var kind in new[] { "rate", "cost" })
        foreach (var action in new[] { "created", "updated", "deleted" })
        {
            var message = PricingAnalyticsChange.Create(kind,id,action,DateTimeOffset.UtcNow);
            using var doc = JsonDocument.Parse(message.PayloadJson);
            var root = doc.RootElement;
            Assert.AreEqual(message.EventId,root.GetProperty("eventId").GetGuid());
            Assert.AreEqual(id,root.GetProperty("recordId").GetGuid());
            Assert.AreEqual(kind,root.GetProperty("entityKind").GetString());
            Assert.AreEqual(action,root.GetProperty("action").GetString());
            CollectionAssert.AreEquivalent(new[] { "eventId","sourceService","eventName","schemaVersion",
                "occurredAtUtc","entityKind","recordId","action" }, root.EnumerateObject().Select(x=>x.Name).ToArray());
            Assert.AreNotEqual(message.EventId,PricingAnalyticsChange.Create(kind,id,action,DateTimeOffset.UtcNow).EventId);
        }
        Assert.ThrowsExactly<ArgumentException>(()=>PricingAnalyticsChange.Create("unknown",id,"created",DateTimeOffset.UtcNow));
        Assert.ThrowsExactly<ArgumentException>(()=>PricingAnalyticsChange.Create("rate",Guid.Empty,"created",DateTimeOffset.UtcNow));
    }

    [TestMethod]
    public void DisabledByDefaultAndRejectsSharedStreams()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>()).Build();
        Assert.IsFalse(PricingAnalyticsChange.IsEnabled(config));
        Assert.AreEqual("dhole.analytics.ingestion.events",PricingAnalyticsChange.ResolveStream(config));
        config[PricingAnalyticsChange.EnableKey]="true";
        Assert.IsTrue(PricingAnalyticsChange.IsEnabled(config));
        config["Redis:AnalyticsIngestion:StreamName"]="dhole.pricing.events";
        Assert.ThrowsExactly<InvalidOperationException>(()=>PricingAnalyticsChange.ResolveStream(config));
    }
}
