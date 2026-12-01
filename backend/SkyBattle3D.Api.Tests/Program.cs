using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SkyBattle3D.Api.Data;
using SkyBattle3D.Api.Models;
using SkyBattle3D.Api.Services;
using SkyBattle3D.Network;

var sender=new CaptureSender();
var clock=new TestClock();
var otp=new EmailOtpService(sender,clock);
var device=new PlayerDeviceRegistration(new string('a',64),new string('b',64),"iOS");
const string email="pilot@example.invalid";
void Check(bool ok,string message){if(!ok)throw new Exception(message);Console.WriteLine("EMAIL OTP QA: "+message);}
async Task<(EmailCodeIssued Challenge,string Code)> Issue(string address=email)
{
    var result=await otp.RequestAsync(new(address,device),default);
    Check(result.Status==200 && result.Challenge!=null,"Code issued after delivery");
    return(result.Challenge!,sender.Code!);
}
var first=await Issue();
Check((await otp.RequestAsync(new(email,device),default)).Status==429,"Resend cooldown enforced");
Check(otp.Verify(new(first.Challenge.ChallengeId,first.Code,device with {DeviceProof=new string('c',64)})).VerifiedEmail==null,"Code bound to installation proof");
Check(otp.Verify(new(first.Challenge.ChallengeId,first.Code,device)).VerifiedEmail==email,"Correct code verifies mailbox");
Check(otp.Verify(new(first.Challenge.ChallengeId,first.Code,device)).VerifiedEmail==null,"Consumed code cannot be replayed");
clock.Advance(61);var expired=await Issue();clock.Advance(301);
Check(otp.Verify(new(expired.Challenge.ChallengeId,expired.Code,device)).VerifiedEmail==null,"Expired code rejected");
clock.Advance(901);var guesses=await Issue();
string wrong=guesses.Code=="000000"?"111111":"000000";
for(int i=0;i<5;i++) Check(otp.Verify(new(guesses.Challenge.ChallengeId,wrong,device)).VerifiedEmail==null,"Wrong code rejected");
Check(otp.Verify(new(guesses.Challenge.ChallengeId,guesses.Code,device)).VerifiedEmail==null,"Five failures invalidate challenge");
clock.Advance(901);var raced=await Issue();
var winners=await Task.WhenAll(Enumerable.Range(0,12).Select(_=>Task.Run(()=>otp.Verify(new(raced.Challenge.ChallengeId,raced.Code,device)).VerifiedEmail!=null)));
Check(winners.Count(x=>x)==1,"Concurrent redemption has exactly one winner");
clock.Advance(901);var old=await Issue();clock.Advance(61);var fresh=await Issue();
Check(otp.Verify(new(old.Challenge.ChallengeId,old.Code,device)).VerifiedEmail==null && otp.Verify(new(fresh.Challenge.ChallengeId,fresh.Code,device)).VerifiedEmail==email,"Resend invalidates previous code");
sender.Fail=true;clock.Advance(901);
Check((await otp.RequestAsync(new(email,device),default)).Status==503,"Delivery failure does not issue usable challenge");
sender.Fail=false;
Check(EmailOtpService.NormalizeEmail("Name <pilot@example.invalid>")==null && EmailOtpService.NormalizeEmail("A@Example.Invalid")=="a@example.invalid","Email parsing rejects display/header injection");

string scratch=Path.Combine(Path.GetTempPath(),"skybattle-email-qa-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);
try
{
    var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>()).Build();
    var env=new TestEnvironment();
    var db=new DbConnectionFactory(new DatabaseOptions {Provider=DatabaseProviderKind.Sqlite,ConnectionString=$"Data Source={Path.Combine(scratch,"test.db")}",TablePrefix="qa_",ContentRootPath=Path.GetFullPath("backend/SkyBattle3D.Api")});
    await DatabaseMigrator.InitializeAndSeedAsync(db,NullLogger.Instance);
    var repo=new GameRepository(db,new PlayerAuthSettings(config,env));
    var login=await repo.SignInEmailPlayerAsync(email,device,default);
    string token=login.PlayerToken+"."+device.DeviceProof;
    var published = await repo.GetActivePublishedConfigAsync();
    var omega = published.Items.Single(item => item.AircraftCode == "titanclaw_magma_crown");
    foreach (string code in new[] { "ravager_midnight", "ravager_reaper_overlord" })
    {
        var variant = published.Items.Single(item => item.AircraftCode == code);
        if (variant != (omega with { AircraftCode = code, ClassId = variant.ClassId }))
            throw new Exception($"Published Omega profile differs for {code}.");
        var approved = await repo.VerifyPlayerJoinAsync(new("qa-join-ticket", null, code), default,
            AdminAuthService.Sha256Hex(token));
        if (!approved.JoinAllowed || approved.FallbackApplied || approved.ApprovedClassId != variant.ClassId)
            throw new Exception($"Online join did not approve {code}.");
    }
    Console.WriteLine("RAVAGER API QA PASS — both variants share the published Omega stats and are approved online");
    Check(login.Profile.Device?.Status=="Approved" && !login.Profile.NeedsCallsign && login.Profile.Google.AuthProvider=="EmailOtp","Verified email creates playable iOS account without manual device review");
    Check(await repo.IsValidPlayerTokenAsync(token),"Email session can request an online join ticket");
    var again=await repo.SignInEmailPlayerAsync(email,device,default);
    Check(again.Profile.Player.PlayerId==login.Profile.Player.PlayerId,"Repeated email login retains account and inventory");
    Check(await repo.IsValidPlayerTokenAsync(token)==false,"New device login replaces previous session token");
    var access=again.Profile.Device!;
    await repo.ReviewDeviceAccessAsync(access.AccessId,new("Revoked","Approved","QA block"),"qa","127.0.0.1",default);
    var denied=await repo.SignInEmailPlayerAsync(email,device,default);
    Check(denied.Profile.Device?.Status=="Revoked" && !await repo.IsValidPlayerTokenAsync(denied.PlayerToken+"."+device.DeviceProof),"Email OTP does not override admin revocation");
    var google=await repo.SignInGooglePlayerAsync(new GoogleIdentity("google-qa-subject","cross@example.invalid",true,"Google Pilot"),device with {DeviceCode=new string('d',64),DeviceProof=new string('e',64),Platform="macOS"},default);
    var linked=await repo.SignInEmailPlayerAsync("cross@example.invalid",device,default);
    Check(linked.Profile.Player.PlayerId==google.Profile.Player.PlayerId && linked.Profile.Google.AuthProvider=="Google","Verified existing Google mailbox retains the same account");
    var created=await repo.SignInEmailPlayerAsync("upgrade@example.invalid",device,default);
    var upgraded=await repo.SignInGooglePlayerAsync(new GoogleIdentity("google-upgrade-subject","upgrade@example.invalid",true,"Upgraded Pilot"),device with {DeviceCode=new string('d',64),DeviceProof=new string('e',64),Platform="macOS"},default);
    Check(created.Profile.Player.PlayerId==upgraded.Profile.Player.PlayerId && upgraded.Profile.Device?.Status=="Pending","Google desktop flow retains its device review policy");
    Console.WriteLine("EMAIL OTP QA PASS — delivery, expiry, attempts, proof, replay, concurrency, accounts, inventory identity and admin blocking");

    var windows = new PlayerDeviceRegistration(new string('1', 64), new string('2', 64), "Windows");
    var approvedIdentity = new GoogleIdentity("desktop-auto-1", "desktop-a@example.invalid", true, "Desktop A");
    var pendingDesktop = await repo.SignInGooglePlayerAsync(approvedIdentity, windows, default);
    string desktopToken = pendingDesktop.PlayerToken + "." + windows.DeviceProof;
    Check(!(await repo.GetDesktopDevicePolicyAsync(default)).Enabled &&
        pendingDesktop.Profile.Device?.Status == "Pending", "Desktop auto-approval starts disabled");
    var enabled = await repo.UpdateDesktopDevicePolicyAsync(true, "qa", "127.0.0.1", default);
    var autoProfile = await repo.GetSignedInPilotAsync(desktopToken, default);
    Check(enabled.Enabled && enabled.UpdatedBy == "qa" && autoProfile?.Device?.Status == "Approved",
        "An existing eligible desktop session is approved on profile refresh");
    var named = await repo.UpdatePilotCallsignAsync(desktopToken, "Desktop Pilot QA", default);
    Check(named.Status == 200 && await repo.IsValidPlayerTokenAsync(desktopToken),
        "Auto-approved desktop can finish setup and enter online play");
    var listedDevices = await repo.ListDeviceAccessAsync(null, "Approved", autoProfile!.Player.PlayerId, default);
    Check(listedDevices.Single().ReviewedBy == "DesktopAutoApproval",
        "Admin device list shows automatic approval and its source");

    var shared = await repo.SignInGooglePlayerAsync(
        new("desktop-shared-2", "desktop-b@example.invalid", true, "Desktop B"), windows, default);
    Check(shared.Profile.Device?.Status == "Pending" &&
        (await repo.GetSignedInPilotAsync(shared.PlayerToken + "." + windows.DeviceProof, default))?.Device?.Status == "Pending",
        "A desktop previously registered by another account remains pending");
    var mac = windows with { DeviceCode = new string('3', 64), Platform = "macOS" };
    var freshMac = await repo.SignInGooglePlayerAsync(
        new("desktop-mac-3", "desktop-c@example.invalid", true, "Desktop C"), mac, default);
    Check(freshMac.Profile.Device?.Status == "Approved", "Eligible macOS is approved during the first Google sign-in");
    var revoked = await repo.ReviewDeviceAccessAsync(listedDevices.Single().Id,
        new("Revoked","Approved","QA revoke"), "qa", "127.0.0.1", default);
    var retry = await repo.SignInGooglePlayerAsync(approvedIdentity, windows, default);
    var newMachine = await repo.SignInGooglePlayerAsync(approvedIdentity,
        windows with { DeviceCode = new string('4', 64) }, default);
    Check(revoked.Ok && retry.Profile.Device?.Status == "Revoked" && newMachine.Profile.Device?.Status == "Pending",
        "Revocation remains in effect and a new device requires review for that account");
    var rejected = await repo.ReviewDeviceAccessAsync(shared.Profile.Device!.AccessId,
        new("Rejected", "Pending", "QA deny"), "qa", "127.0.0.1", default);
    var retryShared = await repo.SignInGooglePlayerAsync(
        new("desktop-shared-2", "desktop-b@example.invalid", true, "Desktop B"), windows, default);
    Check(rejected.Ok && retryShared.Profile.Device?.Status == "Rejected", "Auto-approval does not override rejection");
    var otherPlatform = await repo.SignInGooglePlayerAsync(
        new("desktop-other-4", "desktop-d@example.invalid", true, "Desktop D"),
        windows with { DeviceCode = new string('5', 64), Platform = "Other" }, default);
    Check(otherPlatform.Profile.Device?.Status == "Pending", "Unrecognized platform stays pending");
    var unverified = await repo.SignInGooglePlayerAsync(
        new("desktop-unverified-5", "desktop-e@example.invalid", false, "Desktop E"),
        windows with { DeviceCode = new string('6', 64) }, default);
    Check((await repo.ListDeviceAccessAsync(null, null, unverified.Profile.Player.PlayerId, default)).Single().Status == "Pending",
        "An unverified email stays pending");
    var disabled = await repo.UpdateDesktopDevicePolicyAsync(false, "qa", "127.0.0.1", default);
    Check(!disabled.Enabled && (await repo.GetSignedInPilotAsync(
        freshMac.PlayerToken + "." + mac.DeviceProof, default))?.Device?.Status == "Approved",
        "Turning off auto-approval preserves previously approved sessions");
    var listedPlayer = (await repo.SearchPlayersAsync("desktop-a@example.invalid")).Single();
    Check(listedPlayer is { AuthProvider: "Google", DesktopApproved: 0, DesktopPending: 1, DesktopBlocked: 1 },
        "Admin account summary can be found by email and reflects desktop access states");
    var firstPage = await repo.SearchPlayersAsync(null, 1);
    var secondPage = await repo.SearchPlayersAsync(null, 1, page: 2);
    Check(firstPage.Count == 2 && secondPage[0].PlayerId == firstPage[1].PlayerId,
        "Admin account directory supports deterministic server-side paging");
    Console.WriteLine("DESKTOP AUTO-APPROVAL QA PASS");

    var deleteLogin = await repo.SignInEmailPlayerAsync("delete@example.invalid", device, default);
    var otherDevice = device with { DeviceCode = new string('e', 64), DeviceProof = new string('f', 64) };
    var otherLogin = await repo.SignInEmailPlayerAsync("delete@example.invalid", otherDevice, default);
    string deleteToken = deleteLogin.PlayerToken + "." + device.DeviceProof;
    string otherToken = otherLogin.PlayerToken + "." + otherDevice.DeviceProof;
    if (!await repo.DeletePlayerAccountAsync(deleteToken, default) || await repo.IsValidPlayerTokenAsync(otherToken) ||
        await repo.DeletePlayerAccountAsync(deleteToken, default))
        throw new Exception("Account deletion did not invalidate both devices or reject a reused session.");
    var recreated = await repo.SignInEmailPlayerAsync("delete@example.invalid", device, default);
    if (recreated.Profile.Player.PlayerId == deleteLogin.Profile.Player.PlayerId)
        throw new Exception("New sign-up reused a deleted player.");
    Console.WriteLine("ACCOUNT DELETION QA PASS — original identity and both sessions removed");

    string outboxDir = Path.Combine(scratch, "outbox");
    int attempts = 0;
    var firstProcess = new MatchResultOutbox(outboxDir, (_, _) =>
    {
        attempts++;
        return Task.FromResult(false);
    });
    firstProcess.Save("match-123", "{\"result\":\"demo\"}");
    await firstProcess.FlushAsync();
    if (attempts != 1 || !File.Exists(Path.Combine(outboxDir, "match-123.json")))
        throw new Exception("A failed submission was not retained.");
    var afterRestart = new MatchResultOutbox(outboxDir, (id, body) =>
    {
        attempts++;
        return Task.FromResult(id == "match-123" && body == "{\"result\":\"demo\"}");
    });
    await afterRestart.FlushAsync();
    await afterRestart.FlushAsync();
    if (attempts != 2 || Directory.EnumerateFiles(outboxDir, "*.json").Any())
        throw new Exception("A pending result did not survive restart or was resent after confirmation.");
    string utc = DateTime.UtcNow.ToString("O");
    var match = new DominationMatchResultRequest("match-reward", 1, "BlueVictory", 25, 4, 120, utc, utc,
        [new(null, recreated.Profile.Player.PlayerId, recreated.Profile.Player.Callsign, 1, "falcon_x", 2, 0)]);
    var awarded = await repo.SubmitDominationMatchResultAsync(match);
    var repeated = await repo.SubmitDominationMatchResultAsync(match);
    if (awarded.Rewards.Single().CoinsAwarded <= 0 || !repeated.Rewards.Single().AlreadyRewarded ||
        awarded.Rewards.Single().NewBalance != repeated.Rewards.Single().NewBalance)
        throw new Exception("Replaying the saved result awarded coins twice.");
    Console.WriteLine("MATCH RESULT QA PASS — retries survive restart and rewards are applied once");

    var originalVersion = await repo.GetActivePublishedConfigAsync();
    var carrierItems = originalVersion.Items.Select(item => item.AircraftCode == "cvn01_colossus"
        ? item with { MaxHealth = 50000 } : item).ToArray();
    var escort = new SurvivalEscortTuning { Count = 2, Model = SurvivalEscortModel.DroneC };
    var cvn = new WarshipSurvivalProfile(new(.04f), new(0f), new(), true, 120, 20, 95, 2400, escort);
    var titan = new WarshipSurvivalProfile(new(), new(), new(), true, 180, 55, 125, 3300, escort);
    var warships = new WarshipBalance(new(2600, 450, 62), cvn, titan);
    var invalid = await repo.SaveDraftVersionAsync(new("Invalid", "", carrierItems,
        warships with { ColossusSurvival = cvn with { Health = new() } }), "qa");
    var draft = await repo.SaveDraftVersionAsync(new("Warships", "", carrierItems, warships), "qa");
    var oldAdminSave = await repo.SaveDraftVersionAsync(new("Older Admin", "", carrierItems), "qa");
    if (invalid.Ok || !draft.Ok || oldAdminSave.Draft?.Warships != warships || (await repo.GetPublishedWarshipsAsync()).Colossus != null)
        throw new Exception("Warship validation, legacy Admin save, or draft isolation failed.");
    await repo.PublishVersionAsync(draft.Draft!.Header.VersionNumber, "qa");
    var resolved = await repo.GetPublishedWarshipsAsync();
    if (resolved.Colossus?.Health != 2000 || resolved.TitanFreighter?.Escort.Model != SurvivalEscortModel.DroneC)
        throw new Exception("Publication did not resolve the inherited hull and separate escort profile.");
    await repo.PublishVersionAsync(originalVersion.Header.VersionNumber, "qa");
    if ((await repo.GetPublishedWarshipsAsync()).Colossus != null)
        throw new Exception("Rollback did not restore the legacy Survival fallback.");
    Console.WriteLine("WARSHIP QA PASS — validation, draft isolation, inherited stats, and rollback");
}
finally { try { Directory.Delete(scratch,true); } catch(IOException){} }

sealed class CaptureSender:ILoginEmailSender
{
    public bool Configured=>true;
    public string? Code;public bool Fail;
    public Task SendCodeAsync(string email,string code,int validMinutes,CancellationToken ct)
    { if(Fail)throw new IOException("Mock delivery failed");Code=code;return Task.CompletedTask; }
}
sealed class TestClock:TimeProvider
{
    private DateTimeOffset _now=DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow()=>_now;
    public void Advance(int seconds)=>_now=_now.AddSeconds(seconds);
}
sealed class TestEnvironment:IHostEnvironment
{
    public string EnvironmentName {get;set;}="Development";
    public string ApplicationName {get;set;}="SkyBattle3D.Api.Tests";
    public string ContentRootPath {get;set;}=Directory.GetCurrentDirectory();
    public IFileProvider ContentRootFileProvider {get;set;}=new NullFileProvider();
}
