using FlowForge.ClientCore;
using Xunit;

namespace FlowForge.ClientCore.Tests;

public sealed class LocalizationTests
{
    [Fact]
    public void Ru_default()
    {
        Localization.Current = Lang.Ru;
        Assert.Equal("Сценарии", Localization.T("nav.workflows"));
    }

    [Fact]
    public void Switch_to_en()
    {
        Localization.Current = Lang.En;
        Assert.Equal("Workflows", Localization.T("nav.workflows"));
        Localization.Current = Lang.Ru;
    }

    [Fact]
    public void Missing_key_returns_key()
    {
        Localization.Current = Lang.Ru;
        Assert.Equal("no.such.key", Localization.T("no.such.key"));
    }
}
