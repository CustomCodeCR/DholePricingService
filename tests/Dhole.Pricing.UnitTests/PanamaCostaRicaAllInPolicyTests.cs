using Dhole.Pricing.Domain.Rates;

namespace Dhole.Pricing.UnitTests;

[TestClass]
public sealed class PanamaCostaRicaAllInPolicyTests
{
    [DataTestMethod]
    [DataRow("Fcl", "PABLB", "Balboa, Panamá", "HNPCR", "Puerto Cortés, Honduras")]
    [DataRow("Fcl", "PABLB", "Balboa, Panamá", null, "Cartagena, Colombia")]
    [DataRow("Fcl", "PABLB", "Balboa, Panamá", "USPFN", "Panama City, Florida")]
    [DataRow("Fcl", "MULTIMODAL_VIA_PANAMA", "Multimodal Vía Panamá", "CRSJO", "San José, Costa Rica")]
    public void MandatoryRoute_UsesAllIn(string mode, string? poeCode, string? poeName, string? podCode, string? podName)
    {
        Assert.IsTrue(PanamaCostaRicaAllInPolicy.Applies(mode, poeCode, poeName, podCode, podName));
    }

    [DataTestMethod]
    [DataRow("CRCAL", "Caldera, Costa Rica", "CRSJO", "San José, Costa Rica")]
    [DataRow("CRMOB", "Moín, Costa Rica", "CRSJO", "San José, Costa Rica")]
    [DataRow("HNPCR", "Puerto Cortés, Honduras", "HNPCR", "Puerto Cortés, Honduras")]
    [DataRow("USPFN", "Panama City, Florida", "USMIA", "Miami, USA")]
    [DataRow(null, null, "CRSJO", "San José, Costa Rica")]
    [DataRow("MULTIMODAL_VIA_PANAMA", "Multimodal Vía Panamá", "PABLB", "Balboa, Panamá")]
    [DataRow("MULTIMODAL_VIA_PANAMA", "Multimodal Vía Panamá", null, null)]
    [DataRow("MULTIMODAL", "Multimodal", "CRSJO", "San José, Costa Rica")]
    public void DirectFclNeverUsesAllIn(string? poeCode, string? poeName, string? podCode, string? podName)
    {
        Assert.IsFalse(PanamaCostaRicaAllInPolicy.Applies("Fcl", poeCode, poeName, podCode, podName));
    }

    [DataTestMethod]
    [DataRow("Lcl")]
    [DataRow("Ftl")]
    [DataRow("Ltl")]
    [DataRow("Air")]
    [DataRow("AirConsol")]
    [DataRow("Multimodal")]
    public void NonFclNeverUsesAllIn(string mode)
    {
        Assert.IsFalse(PanamaCostaRicaAllInPolicy.Applies(mode, "PABLB", "Balboa, Panamá", "CRSJO", "San José, Costa Rica"));
        Assert.IsFalse(PanamaCostaRicaAllInPolicy.Applies(mode, "MULTIMODAL_VIA_PANAMA", "Multimodal Vía Panamá", "CRSJO", "San José, Costa Rica"));
    }

    [DataTestMethod]
    [DataRow("PABLB", "Balboa, Panamá")]
    [DataRow("PA-PTY", "Ciudad de Panamá")]
    [DataRow(null, "Colón, Panamá")]
    [DataRow(null, null)]
    public void DirectPanamaOrMissingPod_IsNotMandatory(string? podCode, string? podName)
    {
        Assert.IsFalse(PanamaCostaRicaAllInPolicy.Applies("Fcl", "PABLB", "Balboa, Panamá", podCode, podName));
    }
}
