using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace SkyBattle3D.Network;

internal sealed record PaymentPackInfo(string Id,string Name,int AmountVnd,int Diamonds,int BonusDiamonds,bool Enabled);
internal sealed record PaymentPayeeInfo(string BankBin,string BankName,string AccountNumber,string AccountName);
internal sealed record PaymentCatalogInfo(bool Available,PaymentPayeeInfo? Payee,PaymentPackInfo[] Packs);
internal sealed record PaymentSnapshotInfo(string OrderId,string PlayerId,string Callsign,PaymentPackInfo Pack,
    PaymentPayeeInfo Payee,string TransferCode,string CreatedAtUtc,string ExpiresAtUtc);
internal sealed record PaymentOrderInfo(PaymentSnapshotInfo Details,string Status,string? ReportedAtUtc,
    string? ApprovedAtUtc,string? ReceiptId,string? LedgerTransactionId,string? BankReference,string? ReviewedBy,
    string? ReviewReason,int UnreadMessages,string EmailStatus,int EmailAttempts,string? EmailSentAtUtc,
    bool SupportSuggested,string? SupportAvailableAtUtc);
internal sealed record PaymentMessageInfo(string Id,string Role,string Text,string CreatedAtUtc);
internal sealed record PaymentThreadInfo(PaymentOrderInfo Order,PaymentMessageInfo[] Messages);
internal sealed record PaymentCreatePayload(string PackId,string IdempotencyKey);
internal sealed record PaymentMessagePayload(string Text,string IdempotencyKey);

public static partial class BackendEconomyClient
{
    [JsonSourceGenerationOptions(PropertyNamingPolicy=JsonKnownNamingPolicy.CamelCase,PropertyNameCaseInsensitive=true)]
    [JsonSerializable(typeof(PaymentCatalogInfo))]
    [JsonSerializable(typeof(PaymentOrderInfo[]))]
    [JsonSerializable(typeof(PaymentOrderInfo))]
    [JsonSerializable(typeof(PaymentThreadInfo))]
    [JsonSerializable(typeof(PaymentCreatePayload))]
    [JsonSerializable(typeof(PaymentMessagePayload))]
    private partial class PaymentsJson : JsonSerializerContext { }

    private static async Task<HttpResponseMessage> PaymentRequestAsync(HttpMethod method,string path,string? body,CancellationToken ct)
    {
        EnsureAccountLoaded();
        if (string.IsNullOrWhiteSpace(PlayerToken)) throw new InvalidOperationException("Hãy đăng nhập trước khi nạp kim cương.");
        string api=ResolveApiBaseUrl();
        if (!Uri.TryCreate(api,UriKind.Absolute,out var uri) ||
            (uri.Scheme!=Uri.UriSchemeHttps && !(uri.Scheme==Uri.UriSchemeHttp && uri.IsLoopback)))
            throw new InvalidOperationException("Thanh toán yêu cầu kết nối HTTPS.");
        using var request=new HttpRequestMessage(method,api+"/api/player/payments"+path);
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",PlayerToken);
        request.Headers.Add("X-SkyBattle-Payment","1");
        if (method!=HttpMethod.Get) request.Content=new StringContent(body??"{}",Encoding.UTF8,"application/json");
        var response=await AccountHttp.SendAsync(request,ct);
        if (!response.IsSuccessStatusCode)
        {
            var error=await ReadAccountErrorAsync(response,ct);
            response.Dispose();
            throw new InvalidOperationException(error.Message);
        }
        return response;
    }

    internal static async Task<PaymentCatalogInfo> PaymentCatalogAsync(CancellationToken ct)
    {
        using var response=await PaymentRequestAsync(HttpMethod.Get,"/catalog",null,ct);
        return JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(ct),PaymentsJson.Default.PaymentCatalogInfo)
            ?? throw new InvalidOperationException("Chưa đọc được gói nạp.");
    }

    internal static async Task<PaymentOrderInfo[]> PaymentOrdersAsync(CancellationToken ct,string? before=null)
    {
        string path="/orders"+(string.IsNullOrEmpty(before)?"":"?before="+Uri.EscapeDataString(before));
        using var response=await PaymentRequestAsync(HttpMethod.Get,path,null,ct);
        return JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(ct),PaymentsJson.Default.PaymentOrderInfoArray)??[];
    }

    internal static async Task<PaymentThreadInfo> PaymentThreadAsync(string id,CancellationToken ct)
    {
        using var response=await PaymentRequestAsync(HttpMethod.Get,"/orders/"+Uri.EscapeDataString(id),null,ct);
        return JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(ct),PaymentsJson.Default.PaymentThreadInfo)
            ?? throw new InvalidOperationException("Chưa đọc được đơn nạp.");
    }

    internal static async Task<PaymentOrderInfo> CreatePaymentAsync(string pack,string key,CancellationToken ct)
    {
        string body=JsonSerializer.Serialize(new PaymentCreatePayload(pack,key),PaymentsJson.Default.PaymentCreatePayload);
        using var response=await PaymentRequestAsync(HttpMethod.Post,"/orders",body,ct);
        return JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(ct),PaymentsJson.Default.PaymentOrderInfo)
            ?? throw new InvalidOperationException("Chưa tạo được đơn nạp.");
    }

    internal static async Task ReportPaymentAsync(string id,CancellationToken ct)
    {
        using var response=await PaymentRequestAsync(HttpMethod.Post,"/orders/"+Uri.EscapeDataString(id)+"/reported","{}",ct);
    }

    internal static async Task SendPaymentMessageAsync(string id,string text,string key,CancellationToken ct)
    {
        string body=JsonSerializer.Serialize(new PaymentMessagePayload(text,key),PaymentsJson.Default.PaymentMessagePayload);
        using var response=await PaymentRequestAsync(HttpMethod.Post,"/orders/"+Uri.EscapeDataString(id)+"/messages",body,ct);
    }

    internal static async Task<byte[]> PaymentDocumentAsync(string id,bool receipt,CancellationToken ct)
    {
        using var response=await PaymentRequestAsync(HttpMethod.Get,"/orders/"+Uri.EscapeDataString(id)+(receipt?"/receipt":"/qr"),null,ct);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }
}
