using System.Text.Json;

namespace Contentverse.Modules.Configuration.Tests;

public sealed class QuickBooksBillRecoveryTests
{
    static QuickBooksBillLink Link()=>new(Guid.NewGuid(),"tenant",Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),"Approved",
        "123",null,"456",null,"INV-1",100,new DateOnly(2026,9,10),null,null,QuickBooksBillLinkStatus.Publishing,null,null,
        QuickBooksPaymentStatus.Unknown,null,null,null,null,1,5,null,null,"tester",DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,null);
    static Dictionary<string,object> Bill(QuickBooksBillLink link)=>new() {
        ["Id"]="789",["SyncToken"]="0",["Balance"]=100,["TotalAmt"]=100,["VendorRef"]=new {value=link.VendorId},
        ["TxnDate"]="2026-09-10",["DocNumber"]="INV-1",["PrivateNote"]=$"Contentverse document | CV-{link.LinkRequestId:N}"
    };
    static string Response(params object[] bills)=>JsonSerializer.Serialize(new {QueryResponse=new {Bill=bills}});
    [Fact]
    public void Only_the_first_attempt_can_create_and_request_identity_is_stable()
    {
        var link=Link();Assert.True(QuickBooksBillRecovery.MayCreate(link));
        Assert.False(QuickBooksBillRecovery.MayCreate(link with {Attempt=2}));
        Assert.False(QuickBooksBillRecovery.MayCreate(link with {ExternalBillId="789"}));
        var settings=new QuickBooksOnlineSettings("https://sandbox-quickbooks.api.intuit.com","123","https://contentverse.example",5,["Approved"]);
        Assert.Contains($"requestid=cv-{link.LinkRequestId:N}",QuickBooksBillRecovery.CreateUri(settings,link.LinkRequestId));
        Assert.Equal(QuickBooksBillRecovery.RequestId(link.LinkRequestId),QuickBooksBillRecovery.RequestId((link with {Attempt=2}).LinkRequestId));
    }
    [Fact]
    public void Exactly_one_matching_bill_can_be_recovered()
    {
        var link=Link();var bill=Bill(link);
        Assert.Equal("789",QuickBooksBillRecovery.Reconcile(Response(bill),link)!.Id);
        Assert.Null(QuickBooksBillRecovery.Reconcile(Response(bill,bill),link));
        Assert.Null(QuickBooksBillRecovery.Reconcile(Response(),link));
        Assert.Null(QuickBooksBillRecovery.Reconcile(Response(bill),link with {LinkRequestId=Guid.NewGuid()}));
    }
    [Theory]
    [InlineData("VendorRef")]
    [InlineData("TxnDate")]
    [InlineData("DocNumber")]
    [InlineData("PrivateNote")]
    public void Missing_identity_fields_cannot_confirm_a_bill(string field)
    {
        var link=Link();var bill=Bill(link);bill.Remove(field);
        Assert.Null(QuickBooksBillRecovery.Reconcile(Response(bill),link));
    }
    [Theory]
    [InlineData("Balance")]
    [InlineData("TotalAmt")]
    [InlineData("Id")]
    [InlineData("SyncToken")]
    public void Incomplete_provider_responses_cannot_be_reported_as_paid(string field)
    {
        var bill=Bill(Link());bill.Remove(field);
        Assert.Throws<JsonException>(()=>QuickBooksBillRecovery.Parse(JsonSerializer.Serialize(new {Bill=bill})));
    }
    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("null")]
    public void Invalid_response_shapes_fail_closed(string response)=>Assert.Throws<JsonException>(()=>QuickBooksBillRecovery.Parse(response));
    [Fact]
    public void Wrong_amount_or_voided_result_requires_review()
    {
        var link=Link();var bill=Bill(link);bill["TotalAmt"]=101;
        Assert.Null(QuickBooksBillRecovery.Reconcile(Response(bill),link));
        bill["TotalAmt"]=100;bill["TxnStatus"]="Voided";
        Assert.Null(QuickBooksBillRecovery.Reconcile(Response(bill),link));
    }
}
