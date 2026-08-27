using System.Numerics;
using DesktopPet.Character;
using DesktopPet.Configuration;
using DesktopPet.Interaction;
using DesktopPet.Physics;
using DesktopPet.Audio;
using DesktopPet.Services.XiaoZhi;
using DesktopPet.Rendering;
using System.Text;

var failures = new List<string>();

void Check(bool condition, string name)
{
    if (!condition) failures.Add(name);
}

var physicsConfig = AppConfig.Default.Physics;
var physics = new DragPhysics(physicsConfig, Vector2.Zero);
physics.BeginDrag(Vector2.Zero);
for (var i = 0; i < 240; i++)
{
    var t = i / 120f;
    physics.SetDragTarget(new Vector2(MathF.Sin(t * 13) * 900, MathF.Cos(t * 9) * 600));
    physics.Step(1f / 120f);
    Check(float.IsFinite(physics.Position.X) && float.IsFinite(physics.Position.Y), "physics remains finite");
    Check(physics.Velocity.Length() <= physicsConfig.MaxVelocity + .1, "velocity clamp");
    Check(Math.Abs(physics.Stretch) <= physicsConfig.MaxStretch + .001, "deformation clamp");
    Check(physics.SpringOffset.Length() <= physicsConfig.MaxOffset + .1, "spring lag clamp");
}
physics.EndDrag();
for (var i = 0; i < 720; i++) physics.Step(1f / 120f);
Check(physics.Velocity.Length() < 1f, "release velocity settles");
Check(Math.Abs(physics.Stretch) < .002f, "release deformation settles");

var localField = LocalDeformationField.Create(new Vector2(200, 200), Vector2.UnitX, BodyRegion.Head,
    400, 600, .08f, 0, .04f, Vector2.Zero);
Check(Vector2.Distance(LocalDeformationField.Deform(localField.PivotPixels, localField), localField.PivotPixels) < .001f,
    "local deformation keeps grabbed pivot fixed");
var nearSource = new Vector2(245, 210);
var nearDeformed = LocalDeformationField.Deform(nearSource, localField);
Check(Vector2.Distance(nearSource, nearDeformed) > .5f, "local deformation affects nearby pixels");
var farSource = new Vector2(390, 580);
Check(LocalDeformationField.Deform(farSource, localField) == farSource, "local deformation leaves distant body unchanged");
var inverseRecovered = LocalDeformationField.Inverse(nearDeformed, localField);
Check(Vector2.Distance(inverseRecovered, nearSource) < .08f, "local deformation inverse supports hit testing");

var pullPhysics = new LocalPullPhysics();
pullPhysics.Begin(80);
pullPhysics.SetPointerDelta(new Vector2(400, 0));
for (var i = 0; i < 180; i++) pullPhysics.Step(1f / 120f);
Check(pullPhysics.Offset.X is > 40 and < 59 && Math.Abs(pullPhysics.Offset.Y) < .01f,
    "strong local pull saturates inside influence radius");
var pulledField = LocalDeformationField.Create(new Vector2(200, 400), Vector2.UnitX, BodyRegion.Leg,
    400, 600, 0, 0, 0, pullPhysics.Offset);
Check(LocalDeformationField.Deform(pulledField.PivotPixels, pulledField).X > pulledField.PivotPixels.X + 40,
    "grabbed thigh pixel follows local pull");
Check(LocalDeformationField.Deform(new Vector2(200, 150), pulledField) == new Vector2(200, 150),
    "local thigh pull leaves upper body unchanged");
pullPhysics.End();
for (var i = 0; i < 480; i++) pullPhysics.Step(1f / 120f);
Check(pullPhysics.Offset.Length() < .1f, "local pull recoils and settles");

var clickManager = new InteractionManager();
var clickKinds = new List<InteractionKind>();
clickManager.Interaction += value => clickKinds.Add(value.Kind);
clickManager.Enter(BodyRegion.Head, Vector2.Zero, new Vector2(100, 100), .9);
clickManager.Begin(BodyRegion.Head, Vector2.Zero, new Vector2(100, 100), 1, PointerButton.Left);
clickManager.Move(Vector2.One, new Vector2(102, 101), 1.05, PointerButton.Left);
clickManager.End(Vector2.One, new Vector2(102, 101), 1.1, PointerButton.Left);
Check(clickKinds.Contains(InteractionKind.Click) && !clickKinds.Contains(InteractionKind.DragStart), "click threshold");
clickManager.Leave(Vector2.Zero, Vector2.Zero, 1.2);
Check(clickKinds.Contains(InteractionKind.PointerEnter) && clickKinds.Contains(InteractionKind.PointerLeave), "pointer enter and leave");

clickKinds.Clear();
clickManager.Begin(BodyRegion.Torso, Vector2.Zero, Vector2.Zero, 2, PointerButton.Left);
clickManager.Move(new Vector2(10), new Vector2(10), 2.02, PointerButton.Left);
clickManager.End(new Vector2(14), new Vector2(14), 2.08, PointerButton.Left);
Check(clickKinds.Contains(InteractionKind.DragStart) && clickKinds.Contains(InteractionKind.DragEnd), "drag event sequence");

var hitPixels = new byte[4 * 4];
hitPixels[2] = 255;
hitPixels[3] = 255;
var hitMap = new BodyHitMap(2, 2, hitPixels);
Check(hitMap.GetRegion(0, 0) == BodyRegion.Head, "red hit-map region");
Check(hitMap.GetRegion(1, 1) == BodyRegion.None, "transparent hit-map region");
var authoredPixels = new byte[4 * 4];
authoredPixels[1] = 255; authoredPixels[3] = 255;
authoredPixels[4] = 255; authoredPixels[7] = 255;
authoredPixels[8] = 255; authoredPixels[9] = 255; authoredPixels[11] = 255;
authoredPixels[12] = 128; authoredPixels[13] = 128; authoredPixels[14] = 128; authoredPixels[15] = 255;
var authoredHitMap = new BodyHitMap(2, 2, authoredPixels);
Check(authoredHitMap.GetRegion(0, 0) == BodyRegion.Cheek &&
      authoredHitMap.GetRegion(1, 0) == BodyRegion.Chest &&
      authoredHitMap.GetRegion(0, 1) == BodyRegion.Leg &&
      authoredHitMap.GetRegion(1, 1) == BodyRegion.GenericCharacter,
    "authored soft-body hit-map palette");
Check(BodyRegionClassifier.Classify(.37f, .21f) == BodyRegion.Face, "procedural face fallback");
Check(BodyRegionClassifier.Classify(.72f, .22f) == BodyRegion.Hair, "procedural hair fallback");
Check(BodyRegionClassifier.Classify(.5f, .50f) == BodyRegion.Torso, "procedural torso fallback");
Check(BodyRegionClassifier.Classify(.5f, .75f) == BodyRegion.Leg, "procedural leg fallback");
Check(BodyRegionClassifier.Classify(.283f, .286f) == BodyRegion.Cheek &&
      BodyRegionClassifier.Classify(.455f, .392f) == BodyRegion.Chest,
    "procedural cheek and chest fallback");
Check(BodyRegionCapabilities.SupportsLocalPull(BodyRegion.Cheek) &&
      BodyRegionCapabilities.SupportsLocalPull(BodyRegion.Chest) &&
      BodyRegionCapabilities.SupportsLocalPull(BodyRegion.Leg) &&
      !BodyRegionCapabilities.SupportsLocalPull(BodyRegion.Face) &&
      !BodyRegionCapabilities.SupportsLocalPull(BodyRegion.Arm) &&
      !BodyRegionCapabilities.SupportsLocalPull(BodyRegion.Hair) &&
      !BodyRegionCapabilities.SupportsLocalPull(BodyRegion.Torso) &&
      !BodyRegionCapabilities.SupportsLocalPull(BodyRegion.Skirt) &&
      !BodyRegionCapabilities.SupportsLocalPull(BodyRegion.Foot),
    "local pull is limited to authored cheeks, chest and legs");

var state = new CharacterStateMachine();
state.SetBaseState(CharacterBaseState.Thinking);
state.PlayReaction("happy", 5, .5);
Check(state.CurrentExpression == "happy", "temporary expression priority");
state.Update(5.6);
Check(state.CurrentExpression == "pout", "base state resumes");

var opusFormat = new DesktopPet.Audio.AudioFormat(16000, 1, 60);
var sourcePcm = new short[opusFormat.SamplesPerFrame];
for (var i = 0; i < sourcePcm.Length; i++)
    sourcePcm[i] = (short)(Math.Sin(i * Math.Tau * 440 / opusFormat.SampleRate) * 7000);
var encoded = new byte[4000];
using var opusEncoder = new ManagedOpusEncoder(opusFormat);
var encodedLength = opusEncoder.Encode(sourcePcm, encoded);
using var opusDecoder = new ManagedOpusDecoder(16000, 1);
var decoded = new short[16000 * 120 / 1000];
var decodedLength = opusDecoder.Decode(encoded.AsSpan(0, encodedLength), decoded);
Check(encodedLength is > 0 and < 4000, "Opus frame encodes");
Check(decodedLength == opusFormat.SamplesPerFrame, "Opus frame decodes at negotiated duration");
var analyzer = new AudioLevelAnalyzer();
Check(analyzer.Analyze(decoded.AsSpan(0, decodedLength)) > .01f, "decoded PCM RMS");

var queue = new PcmFrameQueue(3);
Check(queue.TryWrite(sourcePcm), "PCM queue write");
var queued = await queue.ReadAsync(CancellationToken.None);
Check(queued.Length == sourcePcm.Length, "PCM queue read");

var pcmBytes = new byte[sourcePcm.Length * 2];
Buffer.BlockCopy(sourcePcm, 0, pcmBytes, 0, pcmBytes.Length);
var assembledFrames = new List<short[]>();
var assembler = new Pcm16FrameAssembler(sourcePcm.Length);
assembler.Push(pcmBytes.AsSpan(0, 317), frame => assembledFrames.Add(frame.ToArray()));
assembler.Push(pcmBytes.AsSpan(317, 911), frame => assembledFrames.Add(frame.ToArray()));
assembler.Push(pcmBytes.AsSpan(1228), frame => assembledFrames.Add(frame.ToArray()));
Check(assembledFrames.Count == 1 && assembledFrames[0].SequenceEqual(sourcePcm), "PCM assembler preserves odd chunk boundaries");

var playbackDenied = false;
try { AudioDevicePolicy.DemandPlaybackAllowed(AppConfig.Default.Audio); }
catch (InvalidOperationException) { playbackDenied = true; }
Check(playbackDenied, "physical playback disabled by default");
var captureDenied = false;
try { AudioDevicePolicy.DemandCaptureAllowed(AppConfig.Default.Audio); }
catch (InvalidOperationException) { captureDenied = true; }
Check(captureDenied, "microphone capture disabled by default");

var helloJson = XiaoZhiProtocol.CreateHello(1, opusFormat, false);
Check(Encoding.UTF8.GetString(helloJson).Contains("\"transport\":\"websocket\""), "official hello transport");
var serverHello = Encoding.UTF8.GetBytes("""{"type":"hello","transport":"websocket","session_id":"s1","audio_params":{"format":"opus","sample_rate":24000,"channels":1,"frame_duration":60}}""");
Check(XiaoZhiMessageParser.TryParse(serverHello, out var parsedHello) && parsedHello?.SessionId == "s1" && parsedHello.AudioParameters?.SampleRate == 24000,
    "server hello parsing and negotiated downlink");
Check(!XiaoZhiMessageParser.TryParse("not-json"u8, out _), "malformed XiaoZhi JSON rejected");
Check(!XiaoZhiMessageParser.TryParse("{}"u8, out _), "XiaoZhi JSON without type rejected");

var profile = new CharacterProfile(" Test ", " Persona ", " Speech ", " Response ", 99).Normalize();
Check(profile.Name == "Test" && profile.ResponseLength == 5, "character profile normalization");
var context = new CharacterContextBuilder().Build(profile, CharacterMemorySnapshot.Empty, new CharacterRuntimeState("Idle", "normal"));
Check(context.Text.Contains("Persona") && context.Text.Contains("관계 단계"), "local character context composition");
var localConversation = new DesktopPet.Conversation.LocalCharacterConversationBackend();
var localGreeting = await localConversation.ReplyAsync("안녕", profile, context, CancellationToken.None);
Check(localGreeting.Contains(profile.Name) && localConversation.Name.Contains("로컬"),
    "silent typed-chat fallback is explicitly local and persona-aware");
IXiaoZhiPersonaBridge personaBridge = new UnsupportedOfficialXiaoZhiPersonaBridge();
var personaSync = await personaBridge.SynchronizeAsync(profile, context, CancellationToken.None);
Check(!personaBridge.PersonaSyncSupported && !personaBridge.ContextSyncSupported && !personaSync.Sent,
    "unsupported official persona bridge sends nothing");
var capabilities = XiaoZhiCloudCapabilities.OfficialSourceReview;
Check(capabilities.OfficialCloudConnection == XiaoZhiCapabilityStatus.Supported &&
      capabilities.RuntimePersonaInjection == XiaoZhiCapabilityStatus.Unsupported &&
      capabilities.DesktopDeviceActivation == XiaoZhiCapabilityStatus.Unconfirmed,
    "official XiaoZhi capability boundary");
var identity = XiaoZhiDeviceIdentity.Create();
Check(identity.DeviceId.Length == 17 && Guid.TryParse(identity.ClientId, out _), "persistent identity value formats");
var wakeWordJson = Encoding.UTF8.GetString(XiaoZhiProtocol.CreateWakeWordDetected("s1", "Hi XiaoZhi"));
Check(wakeWordJson.Contains("\"state\":\"detect\"") && wakeWordJson.Contains("\"text\":\"Hi XiaoZhi\""),
    "text field is restricted to official wake-word detect message");

var profilePath = Path.Combine(Path.GetTempPath(), $"desktop-pet-profile-{Guid.NewGuid():N}.json");
var profileStore = new CharacterProfileStore(profilePath);
await profileStore.SaveAsync(profile);
var reloadedProfile = await new CharacterProfileStore(profilePath).LoadAsync();
Check(reloadedProfile == profile, "character profile JSON persistence");
if (File.Exists(profilePath)) File.Delete(profilePath);

var memoryPath = Path.Combine(Path.GetTempPath(), $"desktop-pet-memory-{Guid.NewGuid():N}.db");
await using (var memoryDatabase = new CharacterMemoryDatabase(memoryPath))
{
    await memoryDatabase.InitializeAsync();
    await memoryDatabase.RecordInteractionAsync(BodyRegion.Face, InteractionKind.Click);
    await memoryDatabase.RecordInteractionAsync(BodyRegion.Torso, InteractionKind.DragEnd);
    await memoryDatabase.SaveUserProfileAsync("사용자는 테스트를 중요하게 생각한다.");
    await memoryDatabase.SaveConversationSummaryAsync("국소 변형과 공식 클라우드 경계를 검증했다.");
    await memoryDatabase.AddImportantMemoryAsync("외부 스피커를 임의로 사용하지 않는다.", 1);
    await memoryDatabase.UpdateLastSeenAsync();
    var memorySnapshot = await memoryDatabase.ReadSnapshotAsync();
    Check(memorySnapshot.InteractionCount == 2 && memorySnapshot.HeadInteractionCount == 1 && memorySnapshot.FaceInteractionCount == 1 && memorySnapshot.DragCount == 1,
        "SQLite interaction counters");
    Check(memorySnapshot.UserProfile?.Contains("테스트") == true && memorySnapshot.RecentConversationSummary?.Contains("국소 변형") == true,
        "SQLite semantic memory layers");
    Check(memorySnapshot.LastSeen is not null && memorySnapshot.LastInteraction is not null, "SQLite relationship timestamps");
}
foreach (var suffix in new[] { "", "-wal", "-shm" })
{
    var path = memoryPath + suffix;
    if (File.Exists(path)) File.Delete(path);
}

var identityPath = Path.Combine(Path.GetTempPath(), $"desktop-pet-identity-{Guid.NewGuid():N}.json");
var bootstrapHandler = new QueueHttpHandler(
    new HttpResponseMessage(System.Net.HttpStatusCode.OK)
    {
        Content = new StringContent("""{"activation":{"message":"bind","code":"123456","challenge":"c","timeout_ms":30000},"websocket":{"url":"wss://example.invalid/xiaozhi/v1/","token":"secret","version":1}}""",
            Encoding.UTF8, "application/json")
    },
    new HttpResponseMessage(System.Net.HttpStatusCode.Accepted));
using (var bootstrapClient = new OfficialXiaoZhiBootstrapClient(AppConfig.Default.XiaoZhi,
           new XiaoZhiDeviceIdentityStore(identityPath), bootstrapHandler))
{
    var bootstrapResult = await bootstrapClient.BootstrapAsync(CancellationToken.None);
    Check(bootstrapResult.Activation?.Code == "123456" && bootstrapResult.WebSocket?.ProtocolVersion == 1,
        "official OTA response parsing");
    Check(bootstrapHandler.LastRequestHeaders?.Contains("Activation-Version: 1") == true &&
          bootstrapHandler.LastRequestHeaders.Contains("Device-Id:") && bootstrapHandler.LastRequestHeaders.Contains("Client-Id:"),
        "official OTA identity headers");
    var activationPoll = await bootstrapClient.PollActivationV1Async(bootstrapResult.Identity, CancellationToken.None);
    Check(activationPoll == XiaoZhiActivationPollResult.Pending, "official activation HTTP 202 mapping");
}
if (File.Exists(identityPath)) File.Delete(identityPath);

if (failures.Count > 0)
{
    Console.Error.WriteLine($"FAILED: {string.Join(", ", failures.Distinct())}");
    return 1;
}

Console.WriteLine("PASS: physics, localized deformation, interaction, hit map, state priority, PCM assembly, Opus roundtrip, silent audio policy, local persona/context boundary, XiaoZhi protocol parsing");
return 0;

sealed class QueueHttpHandler(params HttpResponseMessage[] responses) : HttpMessageHandler
{
    private readonly Queue<HttpResponseMessage> responses = new(responses);
    public string? LastRequestHeaders { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        LastRequestHeaders = string.Join(Environment.NewLine, request.Headers.SelectMany(header => header.Value.Select(value => $"{header.Key}: {value}")));
        return Task.FromResult(responses.Dequeue());
    }
}
