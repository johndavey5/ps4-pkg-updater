using PS4PkgUpdater.Core;
using Xunit;

namespace PS4PkgUpdater.Tests;

public class UpdateClientTests
{
    [Fact]
    public void BuildsSonyUpdateUrl()
    {
        var url = PsnUpdateClient.GetUpdateXmlUrl("cusa00900");
        Assert.StartsWith("https://gs-sec.ww.np.dl.playstation.net/plo/np/CUSA00900/", url);
        Assert.EndsWith("/CUSA00900-ver.xml", url);
        Assert.Matches("/[0-9a-f]{64}/", url);
        Assert.Throws<ArgumentException>(() => PsnUpdateClient.GetUpdateXmlUrl("not-a-title"));
    }

    [Fact]
    public void ParsesUpdateXml()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <titlepatch status="alive" titleid="CUSA00001">
              <tag name="ABCD" mandatory="false">
                <package version="01.09" size="123456789" digest="aa" manifest_url="http://example.playstation.net/m.json" content_id="UP0000-CUSA00001_00-TEST000000000000" system_ver="83886080" type="cumulative">
                  <paramsfo><title>Test Game</title></paramsfo>
                </package>
              </tag>
            </titlepatch>
            """;
        var info = PsnUpdateClient.ParseUpdateXml("CUSA00001", xml);
        Assert.Equal("Test Game", info.Title);
        var p = Assert.Single(info.Packages);
        Assert.Equal("01.09", p.Version);
        Assert.Equal(123456789, p.Size);
        Assert.Equal("5.00", p.SystemVersionText);
        Assert.Same(p, info.Latest);
    }

    [Fact]
    public void EmptyOrErrorXmlMeansNoUpdates()
    {
        Assert.Empty(PsnUpdateClient.ParseUpdateXml("CUSA00001", "").Packages);
        Assert.Empty(PsnUpdateClient.ParseUpdateXml("CUSA00001", "<Error><Code>NoSuchKey</Code></Error>").Packages);
    }

    [Fact]
    public void ParsesManifestAndSuggestsFileName()
    {
        const string json = """
            {"originalFileSize":30,"packageDigest":"x","numberOfSplitFiles":2,"pieces":[
              {"url":"http://gs2.ww.prod.dl.playstation.net/a/UP0000-CUSA00001_00-TEST-A0109-V0100_1.pkg","fileOffset":20,"fileSize":10,"hashValue":"00"},
              {"url":"http://gs2.ww.prod.dl.playstation.net/a/UP0000-CUSA00001_00-TEST-A0109-V0100_0.pkg","fileOffset":0,"fileSize":20,"hashValue":"00"}]}
            """;
        var pieces = PsnUpdateClient.ParseManifest(json);
        Assert.Equal(0, pieces[0].FileOffset);
        var pkg = new UpdatePackage { Version = "01.09", Pieces = pieces };
        Assert.Equal("UP0000-CUSA00001_00-TEST-A0109-V0100.pkg", pkg.SuggestedFileName);
    }
}
