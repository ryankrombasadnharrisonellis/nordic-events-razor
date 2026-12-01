using QRCoder;

namespace NordicEvents.Web.Lib;

public static class PrintQr
{
    // The QR code as inline SVG (made here, no outside service)
    public static string Svg(string code)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(code, QRCodeGenerator.ECCLevel.M);
        return new SvgQRCode(data).GetGraphic(new System.Drawing.Size(240, 240), "#000000", "#ffffff", drawQuietZones: true);
    }
}
