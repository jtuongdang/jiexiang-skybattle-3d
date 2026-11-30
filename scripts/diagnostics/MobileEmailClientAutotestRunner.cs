using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Mobile;
using SkyBattle3D.Network;

namespace SkyBattle3D.Diagnostics;

/// <summary>Exercises the actual email HTTP client and generated JSON metadata against a loopback-only fixture.</summary>
public partial class MobileEmailClientAutotestRunner : Node
{
    private const string Profile="""{"player":{"playerId":"qa-email","callsign":"Pilot-QA","coinBalance":0,"selectedAircraftCode":"falcon_x"},"google":{"email":"pilot@example.invalid","emailVerified":true,"googleName":"Pilot","lastSignInAtUtc":"2026-11-28T00:00:00Z","authProvider":"EmailOtp"},"sessionExpiresAtUtc":"2026-12-28T00:00:00Z","needsCallsign":false,"device":{"deviceCode":"qa","platform":"iOS","status":"Approved","accessId":"qa-device"}}""";
    public override async void _Ready()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var listener=new TcpListener(IPAddress.Loopback,18518);
        try
        {
            Check(OS.HasFeature("editor") && DisplayServer.GetName()=="headless" && MobilePlatform.OnlineEnabled &&
                BackendEconomyClient.ResolveApiBaseUrl()=="http://127.0.0.1:18518" &&
                Array.IndexOf(OS.GetCmdlineUserArgs(),"--account-file")>=0,"Account fixture is isolated from production");
            listener.Start();
            Task fixture=Serve(listener,timeout.Token);
            var code=await BackendEconomyClient.RequestEmailCodeAsync(" pilot@example.invalid ",timeout.Token);
            Check(code.Challenge?.ChallengeId=="qa-challenge","Client reads email challenge with generated JSON metadata");
            var login=await BackendEconomyClient.VerifyEmailCodeAsync(code.Challenge!.ChallengeId,"123456",timeout.Token);
            Check(login.Profile is {DeviceApproved:true} && login.Profile.Google.AuthProvider=="EmailOtp","Client accepts verified email account and approved device");
            Check(BackendEconomyClient.PlayerToken.StartsWith("pdt_qa."),"Session token retains installation proof");
            var restore=await BackendEconomyClient.ReadSignedInProfileAsync(timeout.Token);
            Check(restore.Profile?.Player.Callsign=="Pilot-QA","Stored session restores account profile");
            var inventory=await BackendEconomyClient.SyncHangarStateAsync("Pilot-QA",timeout.Token);
            Check(inventory?.ByClass[SkyBattle3D.Flight.AircraftClassId.FalconX].IsOwned==true,
                "Online preflight reads owned aircraft with generated JSON metadata");
            var ticket=await BackendEconomyClient.GetJoinTicketAsync(timeout.Token);
            Check(ticket.Ticket=="join_fixture","Email session requests join ticket through existing authentication path");
            Check(await BackendEconomyClient.SignOutGoogleAsync(timeout.Token) && BackendEconomyClient.PlayerToken.Length==0,"Logout removes local session");
            await fixture;
            GD.Print("MOBILE EMAIL CLIENT QA PASS — typed request JSON, email verification, device proof, profile restore, join ticket and logout");
            GetTree().Quit();
        }
        catch(Exception ex){GD.PushError(ex.ToString());GetTree().Quit(1);}
    }
    private static async Task Serve(TcpListener listener,CancellationToken ct)
    {
        string[] paths={"/api/player/auth/email/request","/api/player/auth/email/verify","/api/player/profile",
            "/api/player/session","/api/hangar/state","/api/player/auth/join-ticket","/api/player/auth/logout"};
        for(int index=0;index<paths.Length;index++)
        {
            using var client=await listener.AcceptTcpClientAsync(ct);
            using var stream=client.GetStream();
            using var reader=new StreamReader(stream,Encoding.UTF8,leaveOpen:true);
            string line=await reader.ReadLineAsync(ct)??"";
            Check(line.Split(' ')[1]==paths[index],"Client uses expected account endpoint");
            int length=0;bool authorized=false;
            while(!string.IsNullOrEmpty(line=await reader.ReadLineAsync(ct)??""))
            {
                if(line.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase))length=int.Parse(line[15..].Trim());
                if(line.StartsWith("Authorization: Bearer pdt_qa.",StringComparison.Ordinal))authorized=true;
            }
            if(index>=2)Check(authorized,"Authenticated calls include device-bound bearer credential");
            if(length>0)
            {
                char[] data=new char[length];
                Check(await reader.ReadBlockAsync(data.AsMemory(),ct)==length,"Request body is complete");
                using var doc=JsonDocument.Parse(new string(data));
                if(index<2)
                {
                    Check(doc.RootElement.GetProperty("device").GetProperty("platform").GetString()=="iOS","Request serializes iOS installation identity");
                    if(index==0) Check(doc.RootElement.GetProperty("email").GetString()=="pilot@example.invalid","Email input is trimmed");
                    else Check(doc.RootElement.GetProperty("code").GetString()=="123456","Verification serializes six-digit code");
                }
                else Check(doc.RootElement.GetProperty("callsign").GetString()=="Pilot-QA","Session sync preserves callsign");
            }
            string body=index switch
            {
                0=>"""{"message":"sent","challenge":{"challengeId":"qa-challenge","expiresInSeconds":300,"resendAfterSeconds":60}}""",
                1=>"{\"playerToken\":\"pdt_qa\",\"profile\":"+Profile+"}",
                2=>Profile,
                3=>"""{"playerId":"qa-email","issuedPlayerToken":null}""",
                4=>"""{"player":{"playerId":"qa-email","callsign":"Pilot-QA","coinBalance":0,"selectedAircraftCode":"falcon_x"},"activeConfigVersion":1,"aircraft":[{"aircraftCode":"falcon_x","classId":0,"acquisitionMode":"Free","coinPrice":0,"isOwned":true}]}""",
                5=>"{\"ticket\":\"join_fixture\"}",
                _=>""
            };
            byte[] bytes=Encoding.UTF8.GetBytes(body);
            byte[] header=Encoding.ASCII.GetBytes($"HTTP/1.1 {(index==6?"204 No Content":"200 OK")}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(header,ct);await stream.WriteAsync(bytes,ct);
        }
    }
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);GD.Print("MOBILE EMAIL QA: "+message);}
}
