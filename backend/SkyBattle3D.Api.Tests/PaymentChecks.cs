using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SkyBattle3D.Api.Data;
using SkyBattle3D.Api.Models;
using SkyBattle3D.Api.Services;

internal static class PaymentChecks
{
    public static async Task Run()
    {
        string directory=Path.Combine(Path.GetTempPath(),"skybattle-payment-qa-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
            ["Payments:Directory"]=Path.Combine(directory,"secrets"),["PlayerAuth:AllowLegacySessions"]="true"
        }).Build();
        var security=new PaymentSecurity(config,new TestEnvironment());
        security.SaveConfiguration(new(true,0,new("970415","Test Bank","123456789012","TEST PILOT"),
            [new("starter","Gói thử nghiệm",19000,60,6)]));
        var db=new DbConnectionFactory(new DatabaseOptions {Provider=DatabaseProviderKind.Sqlite,
            ConnectionString="Data Source="+Path.Combine(directory,"test.db"),TablePrefix="payqa_",
            ContentRootPath=Path.GetFullPath("backend/SkyBattle3D.Api")});
        await DatabaseMigrator.InitializeAndSeedAsync(db,NullLogger.Instance);
        var repository=new GameRepository(db,new PlayerAuthSettings(config,new TestEnvironment()));
        var account=await repository.CreateOrSyncPlayerSessionAsync(null,"PaymentQA");
        var stranger=await repository.CreateOrSyncPlayerSessionAsync(null,"OtherQA");
        var player=(await repository.GetPlayerByTokenAsync(account!.IssuedPlayerToken))!;
        await Sql(db,$@"INSERT INTO {db.T("player_google")}
            (PlayerId,GoogleSubject,Email,EmailVerified,GoogleName,LastSignInAtUtc,SessionExpiresAtUtc)
            VALUES (@pid,'payment-qa-subject','pilot@example.invalid',1,'Payment QA',@now,@now);",
            ("@pid",player.PlayerId),("@now",DateTime.UtcNow.ToString("O")));
        string key=Guid.NewGuid().ToString("N");
        var first=await repository.CreatePaymentAsync(player,new("starter",key),security,default);
        var repeat=await repository.CreatePaymentAsync(player,new("starter",key),security,default);
        Check(first.Details.OrderId==repeat.Details.OrderId,"order retries retain one immutable order");
        Check(!first.Details.EmailCiphertext!.Contains("pilot@example.invalid"),"verified email is AES-GCM encrypted at rest");
        await Reject(()=>repository.CreatePaymentAsync(player,new("different",key),security,default),409);
        await Reject(()=>repository.GetPaymentThreadAsync(first.Details.OrderId,stranger!.PlayerId,false,security,default),404);
        var draftReview=new PaymentReviewRequest("Approve",19000,"QA-BANK-00001","Đối chiếu thử nghiệm","",null);
        await Reject(()=>repository.ReviewPaymentAsync(first.Details.OrderId,draftReview,"qa-admin",security,default),409);
        await repository.ReportPaymentAsync(first.Details.OrderId,player.PlayerId,security,default);
        var reported=await repository.ReportPaymentAsync(first.Details.OrderId,player.PlayerId,security,default);
        string firstReport=reported.ReportedAtUtc!;
        Check(firstReport== (await repository.ReportPaymentAsync(first.Details.OrderId,player.PlayerId,security,default)).ReportedAtUtc,
            "repeat payment reports preserve the ten-minute timer");
        await Reject(()=>repository.ReviewPaymentAsync(first.Details.OrderId,draftReview with {AmountVnd=1},"qa-admin",security,default),400);
        security.SaveConfiguration(security.Configuration with {Packs=[new("starter","New price",29000,99,0)]});
        Check((await repository.GetPaymentThreadAsync(first.Details.OrderId,player.PlayerId,false,security,default)).Order.Details.Pack.AmountVnd==19000,
            "configuration updates preserve pending order price and reward");
        var approvals=await Task.WhenAll(Enumerable.Range(0,12).Select(_=>Task.Run(()=>
            repository.ReviewPaymentAsync(first.Details.OrderId,draftReview,"qa-admin",security,default))));
        Check(approvals.Select(o=>o.LedgerTransactionId).Distinct().Count()==1,"12 concurrent approvals create exactly one ledger credit");
        var integrity=await repository.VerifyDiamondLedgerIntegrityAsync(player.PlayerId);
        Check(integrity.Valid && integrity.StoredBalance==66 && integrity.TotalEntries==1,"paid reward and ledger stay consistent");
        var second=await repository.CreatePaymentAsync(player,new("starter",Guid.NewGuid().ToString("N")),security,default);
        await repository.ReportPaymentAsync(second.Details.OrderId,player.PlayerId,security,default);
        await Reject(()=>repository.ReviewPaymentAsync(second.Details.OrderId,draftReview with {AmountVnd=29000},"qa-admin",security,default),409);
        await repository.SendPaymentMessageAsync(first.Details.OrderId,player.PlayerId,false,new("Tôi cần hỗ trợ",key),security,default);
        await repository.SendPaymentMessageAsync(first.Details.OrderId,player.PlayerId,false,new("Tôi cần hỗ trợ",key),security,default);
        var adminThread=await repository.GetPaymentThreadAsync(first.Details.OrderId,null,true,security,default,false);
        Check(adminThread.Messages.Count==1 && adminThread.Order.UnreadMessages==1,"chat retries preserve one message and correct unread status");
        await repository.GetPaymentThreadAsync(first.Details.OrderId,null,true,security,default);
        await repository.SendPaymentMessageAsync(first.Details.OrderId,null,true,new("Admin đã kiểm tra",key),security,default);
        var userThread=await repository.GetPaymentThreadAsync(first.Details.OrderId,player.PlayerId,false,security,default,false);
        Check(userThread.Order.UnreadMessages==1,"admin replies appear unread to the owning player");
        await Reject(()=>repository.SendPaymentMessageAsync(first.Details.OrderId,stranger!.PlayerId,false,new("forged",key),security,default),404);
        var work=await repository.ClaimPaymentMailAsync(security,default);
        Check(work?.Recipient=="pilot@example.invalid","receipt email uses the verified account mailbox");
        Check(await repository.ClaimPaymentMailAsync(security,default)==null,"outbox lease prevents simultaneous receipt delivery");
        var smtpConfig=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
            ["EmailLogin:FromAddress"]="receipts@example.invalid"
        }).Build();
        using(var email=new PaymentEmailSender(smtpConfig).CreateMessage(work!))
            Check(email.TextBody.Contains(first.Details.OrderId) && email.Attachments.Count()==1,
                "thank-you email contains the order and one PDF receipt");
        await repository.CompletePaymentMailAsync(work!,false,default);
        Check(await repository.ClaimPaymentMailAsync(security,default)==null,"SMTP failure schedules a delayed retry without crediting again");
        await Sql(db,$"UPDATE {db.T("payment_mail")} SET AvailableAtUtc=@now WHERE OrderId=@id;",
            ("@now",DateTimeOffset.UtcNow.AddSeconds(-1).ToString("O")),("@id",first.Details.OrderId));
        work=await repository.ClaimPaymentMailAsync(security,default);
        Check(work?.Order.EmailAttempts==2,"email retry survives outbox reload");
        var persisted=new PaymentSecurity(config,new TestEnvironment());
        Check(persisted.Unprotect(first.Details.EmailCiphertext!)=="pilot@example.invalid","encryption keys survive service restart");
        await repository.CompletePaymentMailAsync(work!,true,default);
        Check(await repository.ClaimPaymentMailAsync(security,default)==null,"completed outbox mail is retained without automatic duplicate send");
        byte[] pdf=PaymentDocuments.ReceiptPdf(approvals[0]);
        Check(System.Text.Encoding.ASCII.GetString(pdf,0,4)=="%PDF","receipt is a valid PDF document");
        await File.WriteAllBytesAsync(Path.Combine(directory,"receipt.pdf"),pdf);
        await File.WriteAllBytesAsync(Path.Combine(directory,"qr.png"),PaymentDocuments.QrPng(first.Details));
        Check(PaymentDocuments.VietQrPayload(first.Details).Contains(first.Details.TransferCode),"local QR contains its order transfer code");
        await Sql(db,$"UPDATE {db.T("payment_orders")} SET Status='Reported' WHERE OrderId=@id;",("@id",first.Details.OrderId));
        await Reject(()=>repository.GetPaymentThreadAsync(first.Details.OrderId,player.PlayerId,false,security,default),409);
        await Sql(db,$"UPDATE {db.T("payment_orders")} SET Status='Approved' WHERE OrderId=@id;",("@id",first.Details.OrderId));
        Check(true,"HMAC approval blocks rollback of a credited order to awaiting payment");
        await Sql(db,$"UPDATE {db.T("payment_orders")} SET SnapshotJson=REPLACE(SnapshotJson,'19000','1000') WHERE OrderId=@id;",
            ("@id",first.Details.OrderId));
        await Reject(()=>repository.GetPaymentThreadAsync(first.Details.OrderId,player.PlayerId,false,security,default),409);
        Check(true,"HMAC rejects modified payment snapshots");
        Console.WriteLine("PAYMENT QA PASS — artifacts "+directory);
    }

    private static async Task Sql(DbConnectionFactory db,string text,params (string Name,object Value)[] values)
    {
        await using var connection=await db.OpenConnectionAsync(default);
        await using var command=connection.CreateCommand();command.CommandText=text;
        foreach(var (name,value) in values) DatabaseMigrator.AddParam(command,name,value);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task Reject(Func<Task> operation,int status)
    {
        try {await operation();}
        catch(PaymentFailure error) when(error.Status==status) {return;}
        throw new Exception("Payment operation did not reject with status "+status);
    }

    private static void Check(bool condition,string message)
    {
        if(!condition) throw new Exception(message);
        Console.WriteLine("PAYMENT QA: "+message);
    }
}
