using DeviceMaster.Hub;

namespace DeviceMaster.Core.Tests;

public class HubDisplayBlackoutTests
{
    [Fact]
    public void TheDisplayOffersBlackoutNotLightsOff()
    {
        // #138: the display's lighting row ends in Blackout (lights + screens dark), not a plain "Off"
        Assert.Contains("setLights({Blackout:true})'>Blackout</button>", HubDisplayPage.Html);
        Assert.DoesNotContain("setLights({RgbOff:true})", HubDisplayPage.Html);
    }
}
