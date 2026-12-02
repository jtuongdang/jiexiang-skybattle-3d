using System.Globalization;
using System.Text;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using QRCoder;
using SkyBattle3D.Api.Models;

namespace SkyBattle3D.Api.Services;

public static class PaymentDocuments
{
    private sealed class ReceiptFonts : IFontResolver
    {
        public byte[] GetFont(string faceName)
        {
            using var stream = typeof(PaymentDocuments).Assembly.GetManifestResourceStream("PaymentReceipt.Inter.ttf")!;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
        public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic) => new("Inter");
    }

    private static readonly object FontGate = new();

    private static string Field(string tag, string value) => tag + Encoding.UTF8.GetByteCount(value).ToString("D2") + value;

    public static string VietQrPayload(PaymentSnapshot snapshot)
    {
        string recipient = Field("00", snapshot.Payee.BankBin) + Field("01", snapshot.Payee.AccountNumber);
        string merchant = Field("00", "A000000727") + Field("01", recipient) + Field("02", "QRIBFTTA");
        string content = Field("00","01") + Field("01","12") + Field("38",merchant) + Field("53","704") +
            Field("54",snapshot.Pack.AmountVnd.ToString(CultureInfo.InvariantCulture)) +
            Field("58","VN") + Field("62",Field("08",snapshot.TransferCode)) + "6304";
        ushort crc = 0xffff;
        foreach (byte value in Encoding.UTF8.GetBytes(content))
        {
            crc ^= (ushort)(value << 8);
            for (int bit = 0; bit < 8; bit++) crc = (ushort)((crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1);
        }
        return content + crc.ToString("X4");
    }

    public static byte[] QrPng(PaymentSnapshot order)
    {
        using var data = QRCodeGenerator.GenerateQrCode(VietQrPayload(order), QRCodeGenerator.ECCLevel.M);
        using var png = new PngByteQRCode(data);
        return png.GetGraphic(7);
    }

    public static byte[] ReceiptPdf(PaymentOrder order)
    {
        if (order.Status != "Approved") throw new PaymentFailure(409, "Biên nhận có sau khi đơn được duyệt.");
        lock (FontGate)
            GlobalFontSettings.FontResolver ??= new ReceiptFonts();
        using var document = new PdfDocument();
        document.Info.Title = "SkyBattle • " + order.ReceiptId;
        document.Info.Author = "SkyBattle 3D";
        var page = document.AddPage();
        using var graphics = XGraphics.FromPdfPage(page);
        var regular = new XFont("Inter", 11);
        var heading = new XFont("Inter", 23);
        var label = new XFont("Inter", 10);
        var navy = new XSolidBrush(XColor.FromArgb(12,32,53));
        var teal = new XSolidBrush(XColor.FromArgb(17,125,143));
        graphics.DrawRectangle(navy, 0, 0, page.Width.Point, 125);
        graphics.DrawString("SkyBattle 3D", heading, XBrushes.White, 44, 54);
        graphics.DrawString("BIÊN NHẬN THANH TOÁN NẠP KIM CƯƠNG", regular, XBrushes.White, 44, 88);
        double y = 165;
        var details = order.Details;
        void Row(string name, string value)
        {
            graphics.DrawString(name, label, XBrushes.Gray, 44, y);
            y += 22;
            string line = "";
            foreach (string word in value.Split(' '))
            {
                if (line.Length > 0 && graphics.MeasureString(line + " " + word, regular).Width > page.Width.Point - 88)
                {
                    graphics.DrawString(line, regular, navy, 44, y);
                    y += 17;
                    line = "";
                }
                line += (line.Length == 0 ? "" : " ") + word;
            }
            graphics.DrawString(line, regular, navy, 44, y);
            y += 35;
        }
        Row("Mã biên nhận", order.ReceiptId!);
        Row("Mã đơn / Nội dung chuyển khoản", details.TransferCode);
        Row("Phi công", details.Callsign + " • " + details.PlayerId);
        Row("Gói nạp", details.Pack.Name);
        Row("Số tiền đã xác nhận", details.Pack.AmountVnd.ToString("N0",CultureInfo.GetCultureInfo("vi-VN")) + " VNĐ");
        Row("Kim cương đã cộng", $"{details.Pack.Diamonds:N0} + {details.Pack.BonusDiamonds:N0} thưởng");
        string account = details.Payee.AccountNumber;
        Row("Phương thức", details.Payee.BankName + " • chuyển khoản • tài khoản đuôi " + account[^4..]);
        Row("Thời gian xác nhận (giờ Việt Nam)", DateTimeOffset.Parse(order.ApprovedAtUtc!).ToOffset(TimeSpan.FromHours(7)).ToString("HH:mm dd/MM/yyyy"));
        graphics.DrawLine(new XPen(teal.Color,1),44,y, page.Width.Point-44,y);
        graphics.DrawString("Cảm ơn bạn đã đồng hành cùng SkyBattle 3D!", regular, navy, 44, y+28);
        graphics.DrawString("Hỗ trợ: mở Lịch sử nạp trong game và chọn đơn này.", label, XBrushes.Gray,44,y+50);
        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }
}
