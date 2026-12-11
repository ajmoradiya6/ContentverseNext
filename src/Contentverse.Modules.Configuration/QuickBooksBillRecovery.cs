using System.Text.Json;

namespace Contentverse.Modules.Configuration;

public sealed record QuickBooksVerifiedBill(string Id,string SyncToken,decimal Balance,decimal Total,bool Voided);

public static class QuickBooksBillRecovery
{
    public static string RequestId(Guid linkId) => $"cv-{linkId:N}";
    public static bool MayCreate(QuickBooksBillLink link) => link.Attempt == 1 && string.IsNullOrWhiteSpace(link.ExternalBillId);
    public static string CreateUri(QuickBooksOnlineSettings settings,Guid linkId) =>
        $"{settings.ApiBaseUri}/v3/company/{settings.RealmId}/bill?requestid={RequestId(linkId)}";
    public static string LookupUri(QuickBooksOnlineSettings settings) =>
        $"{settings.ApiBaseUri}/v3/company/{settings.RealmId}/query?query={Uri.EscapeDataString("SELECT * FROM Bill STARTPOSITION 1 MAXRESULTS 1000")}";
    public static QuickBooksVerifiedBill Parse(string body)
    {
        using var json=JsonDocument.Parse(body);
        if(json.RootElement.ValueKind!=JsonValueKind.Object || !json.RootElement.TryGetProperty("Bill",out var bill))
            throw new JsonException("QuickBooks bill response is missing.");
        return ParseBill(bill);
    }
    private static QuickBooksVerifiedBill ParseBill(JsonElement bill)
    {
        if(bill.ValueKind!=JsonValueKind.Object)throw new JsonException("QuickBooks bill response is invalid.");
        string Required(string name) => bill.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString()! : throw new JsonException($"QuickBooks bill is missing {name}.");
        if(!bill.TryGetProperty("Balance",out var balance) || balance.ValueKind!=JsonValueKind.Number || !balance.TryGetDecimal(out var b)
            || !bill.TryGetProperty("TotalAmt",out var total) || total.ValueKind!=JsonValueKind.Number || !total.TryGetDecimal(out var t)
            || b<0 || t<0 || b>t) throw new JsonException("QuickBooks bill amounts are missing or inconsistent.");
        return new(Required("Id"),Required("SyncToken"),b,t,
            bill.TryGetProperty("TxnStatus",out var state) && state.ValueKind==JsonValueKind.String && state.GetString()=="Voided");
    }
    public static QuickBooksVerifiedBill? Reconcile(string body,QuickBooksBillLink link)
    {
        using var json=JsonDocument.Parse(body);
        if(json.RootElement.ValueKind!=JsonValueKind.Object || !json.RootElement.TryGetProperty("QueryResponse",out var response) || response.ValueKind!=JsonValueKind.Object)
            throw new JsonException("QuickBooks query response is missing.");
        if(!response.TryGetProperty("Bill",out var bills))return null;
        if(bills.ValueKind!=JsonValueKind.Array || bills.GetArrayLength()>1000)throw new JsonException("QuickBooks reconciliation exceeded its bounds.");
        var matches=bills.EnumerateArray().Where(b=>b.ValueKind==JsonValueKind.Object && b.TryGetProperty("PrivateNote",out var note) && note.ValueKind==JsonValueKind.String
            && note.GetString()!.EndsWith($" | CV-{link.LinkRequestId:N}",StringComparison.Ordinal)).ToArray();
        if(matches.Length!=1)return null;
        var match=matches[0];var parsed=ParseBill(match);
        if(!match.TryGetProperty("VendorRef",out var vendor) || vendor.ValueKind!=JsonValueKind.Object
            || !vendor.TryGetProperty("value",out var vendorId) || vendorId.ValueKind!=JsonValueKind.String || vendorId.GetString()!=link.VendorId
            || parsed.Total!=link.Amount || parsed.Voided) return null;
        if(!match.TryGetProperty("TxnDate",out var date) || date.ValueKind!=JsonValueKind.String
            || date.GetString()!=link.TransactionDate.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture))return null;
        if(link.InvoiceNumber is not null && (!match.TryGetProperty("DocNumber",out var invoice) || invoice.ValueKind!=JsonValueKind.String || invoice.GetString()!=link.InvoiceNumber))return null;
        return parsed;
    }
}
