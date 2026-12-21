using LiveBackdrop.Core.Discovery;

namespace LiveBackdrop.Core.Tests;

public class DiscoveryTests
{
    [Fact]
    public void Probe_is_well_formed_xml_for_network_video_transmitters()
    {
        var xml = OnvifDiscovery.BuildProbe(Guid.Empty);
        var doc = System.Xml.Linq.XDocument.Parse(xml);
        Assert.Contains(doc.Descendants(), e => e.Name.LocalName == "Types" && e.Value == "dn:NetworkVideoTransmitter");
    }

    [Fact]
    public void Parses_probe_match_with_name_and_hardware_scopes()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <SOAP-ENV:Envelope xmlns:SOAP-ENV="http://www.w3.org/2003/05/soap-envelope" xmlns:d="http://schemas.xmlsoap.org/ws/2005/04/discovery">
              <SOAP-ENV:Body><d:ProbeMatches><d:ProbeMatch>
                <d:Scopes>onvif://www.onvif.org/type/video_encoder onvif://www.onvif.org/name/Driveway%20Cam onvif://www.onvif.org/hardware/RLC-510A onvif://www.onvif.org/mfr/Reolink</d:Scopes>
                <d:XAddrs>http://[fe80::1]/onvif/device_service http://192.168.1.50:8000/onvif/device_service</d:XAddrs>
              </d:ProbeMatch></d:ProbeMatches></SOAP-ENV:Body>
            </SOAP-ENV:Envelope>
            """;
        var cam = Assert.Single(OnvifDiscovery.ParseProbeMatches(xml, "10.0.0.1"));
        Assert.Equal("Driveway Cam", cam.Name);
        Assert.Equal("192.168.1.50", cam.Host);
        Assert.Equal("http://192.168.1.50:8000/onvif/device_service", cam.OnvifServiceUrl);
        Assert.Equal("Reolink RLC-510A", cam.Details);
        Assert.True(cam.NeedsStreamResolution);
    }

    [Fact]
    public void Ignores_garbage_replies() =>
        Assert.Empty(OnvifDiscovery.ParseProbeMatches("not xml", "h"));

    [Fact]
    public void Password_digest_matches_ws_security_reference()
    {
        // Base64(SHA1(nonce + created + password)), verified independently.
        var nonce = Convert.FromBase64String("LKqI6G/AikKCQrN0zqZFlg==");
        var digest = OnvifClient.PasswordDigest(nonce, "2010-09-16T07:50:45Z", "userpassword");
        Assert.Equal("tuOSpGlFlIXsozq4HFNeeGeFLEI=", digest);
    }

    [Fact]
    public void Parses_onvif_media_responses()
    {
        const string caps = """<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:tt="http://www.onvif.org/ver10/schema"><s:Body><tds:GetCapabilitiesResponse xmlns:tds="http://www.onvif.org/ver10/device/wsdl"><tds:Capabilities><tt:Media><tt:XAddr>http://192.168.1.50:8000/onvif/media</tt:XAddr></tt:Media></tds:Capabilities></tds:GetCapabilitiesResponse></s:Body></s:Envelope>""";
        const string profiles = """<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><trt:GetProfilesResponse xmlns:trt="http://www.onvif.org/ver10/media/wsdl"><trt:Profiles token="MainStream" fixed="true"/><trt:Profiles token="SubStream"/></trt:GetProfilesResponse></s:Body></s:Envelope>""";
        const string uri = """<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:tt="http://www.onvif.org/ver10/schema"><s:Body><trt:GetStreamUriResponse xmlns:trt="http://www.onvif.org/ver10/media/wsdl"><trt:MediaUri><tt:Uri>rtsp://192.168.1.50:554/h264Preview_01_main</tt:Uri></trt:MediaUri></trt:GetStreamUriResponse></s:Body></s:Envelope>""";
        Assert.Equal("http://192.168.1.50:8000/onvif/media", OnvifClient.ParseMediaServiceUrl(caps));
        Assert.Equal("MainStream", OnvifClient.ParseFirstProfileToken(profiles));
        Assert.Equal("rtsp://192.168.1.50:554/h264Preview_01_main", OnvifClient.ParseStreamUri(uri));
    }

    [Fact]
    public void Envelope_without_credentials_has_no_security_header()
    {
        var env = OnvifClient.BuildEnvelope("<x/>", null, null, DateTime.UtcNow, new byte[16]);
        Assert.DoesNotContain("Security", env);
        var withAuth = OnvifClient.BuildEnvelope("<x/>", "admin", "pw", DateTime.UtcNow, new byte[16]);
        Assert.Contains("PasswordDigest", withAuth);
        System.Xml.Linq.XDocument.Parse(withAuth);
    }

    [Fact]
    public void Parses_wyze_bridge_object_keyed_by_camera()
    {
        const string json = """
            {
              "garden-cam": { "nickname": "Garden Cam", "name_uri": "garden-cam", "product_model": "WYZE_CAKP2JFUS", "enabled": true,
                              "rtsp_url": "rtsp://localhost:8554/garden-cam" },
              "garage": { "nickname": "Garage", "name_uri": "garage", "enabled": false },
              "porch": { "nickname": "Porch", "name_uri": "porch" }
            }
            """;
        var cams = WyzeBridgeDiscovery.Parse(json, "192.168.1.10");
        Assert.Equal(2, cams.Count);
        Assert.Equal("Wyze – Garden Cam", cams[0].Name);
        Assert.Equal("rtsp://192.168.1.10:8554/garden-cam", cams[0].StreamUrl); // container 'localhost' replaced
        Assert.Equal("rtsp://192.168.1.10:8554/porch", cams[1].StreamUrl);
    }

    [Fact]
    public void Parses_wyze_bridge_array_shape()
    {
        var cams = WyzeBridgeDiscovery.Parse("""[{"nickname":"Den","name_uri":"den"}]""", "bridge.local");
        Assert.Equal("rtsp://bridge.local:8554/den", Assert.Single(cams).StreamUrl);
    }
}
