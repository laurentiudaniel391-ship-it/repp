using Atlas.Core;
using Atlas.Core.Data;
using Atlas.Core.Diagnostics;
using Atlas.Core.Ggpk;
using Atlas.Core.Input;
using Atlas.Core.Localization;
using Atlas.Core.Memory;
using Atlas.Core.Runtime;
using Atlas.Core.Settings;
using Atlas.Core.Steam;

// Atlas Agent CLI (v1): no license gate, no network, no live-game IO.
// Commands:
//   settings [--file <path>] [--init]     show (or create) settings.json
//   steam-find <steamRoot>                locate PoE2 install under a Steam root
//   patch-dry-run <file> [--minimap] [--darkness] [--shadows] [--lights]
//                              [--monsterhp] [--zeroeffects] [--zoom]
//   mock-run [--ticks N]                  run the agent loop over the mock world
//   input-map [--ticks N] [--screen WxH]  dry-run: translate actions to input events (nothing sent)
//   input-live --confirm --file <settings> [--ticks N] [--pace-ms N] [--with-loot]
//                                         send translated events via SendInput to the
//                                         foreground window (settings gates must pass)
//   ggpk-info <archive.ggpk>            list files in a GGPK archive (read-only)
//   ggpk-plan <archive.ggpk> [flags]    dry-run patch plan + backup manifest JSON
//   bundle-info <index.bin>             dump a Bundles2 index (read-only)
//   dev-fixture <outDir>                write synthetic GGPK + bundle-index fixtures
//   loc-info [--lang <file>]            embedded reference pack + optional subset pack stats
//   data-info [--dir <path>]            counts for drops/currency/rules/sound-banks JSON
//   ggpk-plan --rules <shader-rules.json>  (with ggpk-plan) use data-driven rules
//   ggpk-apply <src> --out <patched> --backup <backup> --manifest <json> [flags]
//   ggpk-restore <patched> --backup <backup> --manifest <json> --out <restored>
//   bundle-read <bundlesDir> <index.bin> <virtualPath>
//   bundle-plan <bundlesDir> <index.bin> --path <virtualPath>... [flags]
//   bundle-apply <bundlesDir> <index.bin> --path ... --out <dir> --backup <dir> --manifest <json> [flags]
//   bundle-restore <patchedDir> --backup <dir> --manifest <json> --out <dir>
//   doctor [--file <settings>] [--steam-root <path>]   environment diagnostics (read-only)
//   live-info [--pid N|--process Name] [--offsets <file>] [--calibration-json]  read-only snapshot probe
//   (--live on mock-run/input-live selects the live memory provider)
return await MainAsync(args);

static async Task<int> MainAsync(string[] args)
{
    if (args.Length == 0)
    {
        Console.WriteLine("Usage: Atlas.Cli <settings|steam-find|patch-dry-run|mock-run> [options]");
        return 2;
    }

    switch (args[0])
    {
        case "settings": return Settings(args);
        case "steam-find": return SteamFind(args);
        case "patch-dry-run": return PatchDryRun(args);
        case "mock-run": return MockRun(args);
        case "input-map": return InputMap(args);
        case "input-live": return InputLive(args);
        case "ggpk-info": return GgpkInfo(args);
        case "ggpk-plan": return GgpkPlan(args);
        case "bundle-info": return BundleInfoCmd(args);
        case "dev-fixture": return DevFixture(args);
        case "loc-info": return LocInfo(args);
        case "data-info": return DataInfo(args);
        case "ggpk-apply": return GgpkApply(args);
        case "ggpk-restore": return GgpkRestore(args);
        case "bundle-read": return BundleRead(args);
        case "bundle-plan": return BundlePlan(args);
        case "bundle-apply": return BundleApply(args);
        case "bundle-restore": return BundleRestore(args);
        case "doctor": return DoctorCmd(args);
        case "live-info": return LiveInfo(args);
        case "probe-level": return ProbeLevel(args);
        case "live-loop": return LiveLoop(args);
        case "path-test": return PathTest(args);
        case "input-hover": return InputHover(args);
        case "bundle-container": return BundleContainerCmd(args);
        case "retail-index": return RetailIndexCmd(args);
        case "retail-read": return RetailReadCmd(args);
        case "retail-plan": return RetailPlanCmd(args);
        case "retail-apply": return RetailApplyCmd(args);
        case "retail-restore": return RetailRestoreCmd(args);
        default:
            Console.Error.WriteLine($"Unknown command: {args[0]}");
            return 2;
    }
}

static int Settings(string[] args)
{
    string path = GetOption(args, "--file") ?? SettingsStore.DefaultFileName;
    bool init = args.Contains("--init");

    if (init && !File.Exists(path))
    {
        SettingsStore.Save(path, new AppSettings());
        Console.WriteLine($"Created {path}");
    }

    AppSettings s = SettingsStore.Load(path);
    Console.WriteLine($"ggpkPath={s.GgpkPath}");
    Console.WriteLine($"minimapReveal={s.MinimapReveal} monsterHp={s.MonsterHp} cameraZoom={s.CameraZoom}");
    Console.WriteLine($"flaskEnabled={s.FlaskEnabled} autolootOn={s.AutolootOn} radius={s.AutolootRadius}");
    return 0;
}

static int SteamFind(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Usage: steam-find <steamRoot>");
        return 2;
    }
    string? install = SteamLocator.FindGameInstall(args[1]);
    Console.WriteLine(install ?? "(not found)");
    return install is null ? 1 : 0;
}

static int PatchDryRun(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Usage: patch-dry-run <file> [flags]");
        return 2;
    }
    string file = args[1];
    var settings = SettingsFromFlags(args);

    string contents = File.ReadAllText(file);
    PatchResult result = ShaderRuleEngine.Apply(Path.GetFileName(file), contents, settings);
    Console.WriteLine($"file={result.FileName} changed={result.Changed} rules=[{string.Join(",", result.AppliedRules)}]");
    if (result.Changed)
    {
        Console.WriteLine("--- patched (dry-run, nothing written) ---");
        Console.WriteLine(result.Patched);
    }
    return 0;
}

static int MockRun(string[] args)
{
    int ticks = 12;
    string? t = GetOption(args, "--ticks");
    if (t is not null && int.TryParse(t, out int parsed))
        ticks = parsed;

    AppSettings settings = LoadOrDemoProfile(args);
    DropCatalog? drops = null;
    CurrencyTracker? tracker = null;
    string? dataDir = GetOption(args, "--data-dir");
    if (dataDir is not null)
    {
        drops = DropCatalog.Load(Path.Combine(dataDir, "drops.json"));
        tracker = CurrencyTracker.Load(Path.Combine(dataDir, "currency.json"));
    }

    var sink = new ListActionSink();
    IActionSink effectiveSink = tracker is null ? sink : new CurrencyCountingSink(sink, tracker);
    ProcessMemoryReader? liveReader = null;
    IGameStateProvider provider;
    try
    {
        if (args.Contains("--live"))
        {
            (liveReader, LiveGameStateProvider live) = OpenLive(args);
            provider = live;
        }
        else
        {
            provider = new MockGameStateProvider();
        }
        var loop = new AgentLoop(settings, provider, effectiveSink, drops);
        loop.RunTicks(ticks);
    }
    catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or IOException or FileNotFoundException)
    {
        Console.Error.WriteLine($"mock-run failed: {ex.Message}");
        return 3;
    }
    finally
    {
        liveReader?.Dispose();
    }

    foreach (AgentAction a in sink.Actions)
        Console.WriteLine($"tick={a.Tick} {a.Kind} {a.Detail}");
    Console.WriteLine($"total actions={sink.Actions.Count}");
    if (tracker is not null)
    {
        foreach (CurrencyEntry e in tracker.Entries)
            Console.WriteLine($"currency: {e.Name} x{e.Count}");
    }
    return 0;
}

static AppSettings SettingsFromFlags(string[] args) => new()
{
    MinimapReveal = args.Contains("--minimap"),
    RemoveDarkness = args.Contains("--darkness"),
    ImprovedShadows = args.Contains("--shadows"),
    BetterLights = args.Contains("--lights"),
    MonsterHp = args.Contains("--monsterhp"),
    ZeroEffects = args.Contains("--zeroeffects"),
    CameraZoom = args.Contains("--zoom"),
    DisableSounds = args.Contains("--sounds"),
    SilentSkills = args.Contains("--silent-skills"),
    SilentMonsters = args.Contains("--silent-monsters"),
};

static int GgpkInfo(string[] args)
{
    if (args.Length < 2) { Console.Error.WriteLine("Usage: ggpk-info <archive.ggpk>"); return 2; }
    try
    {
        using var archive = GgpkReader.Open(args[1]);
        Console.WriteLine($"rootOffset={archive.RootDirectoryOffset} files={archive.Files.Count}");
        foreach (GgpkFileEntry f in archive.Files)
            Console.WriteLine($"  {f.Path} offset={f.RecordOffset} dataLen={f.DataLength}");
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException)
    {
        Console.Error.WriteLine($"ggpk-info failed: {ex.Message}");
        return 3;
    }
}

static (SoundBankCatalog? Skills, SoundBankCatalog? Monsters) LoadSoundCatalogs(string[] args)
{
    string? dir = GetOption(args, "--data-dir");
    if (dir is null)
        return (null, null);
    return (
        SoundBankCatalog.Load(Path.Combine(dir, "silent-skills.json")),
        SoundBankCatalog.Load(Path.Combine(dir, "silent-monsters.json")));
}

static int GgpkPlan(string[] args)
{
    if (args.Length < 2) { Console.Error.WriteLine("Usage: ggpk-plan <archive.ggpk> [flags]"); return 2; }
    try
    {
        AppSettings settings = SettingsFromFlags(args);
        string? rulesFile = GetOption(args, "--rules");
        IReadOnlyList<ShaderRuleDefinition>? definitions =
            rulesFile is not null ? ShaderRuleLoader.Load(rulesFile) : null;
        using var archive = GgpkReader.Open(args[1]);
        var (skills, monsters) = LoadSoundCatalogs(args);
        PatchPlan plan = PatchPlanner.PlanFromSettings(archive, settings, definitions, skills, monsters);
        Console.WriteLine(PatchPlanner.ToManifestJson(plan));
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException)
    {
        Console.Error.WriteLine($"ggpk-plan failed: {ex.Message}");
        return 3;
    }
}

static int BundleInfoCmd(string[] args)
{
    if (args.Length < 2) { Console.Error.WriteLine("Usage: bundle-info <index.bin>"); return 2; }
    try
    {
        BundleIndex index = BundleIndex.Read(args[1]);
        Console.WriteLine($"bundles={index.Bundles.Count} files={index.Files.Count}");
        foreach (BundleInfo b in index.Bundles.Take(10))
            Console.WriteLine($"  bundle {b.Path} offset={b.Offset} size={b.Size} sha256={b.Sha256Hex[..16]}…");
        foreach (BundleFileInfo f in index.Files.Take(10))
            Console.WriteLine($"  file hash=0x{f.NameHash:X16} bundle={f.BundleIndex} off={f.OffsetInBundle} size={f.Size}");
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException)
    {
        Console.Error.WriteLine($"bundle-info failed: {ex.Message}");
        return 3;
    }
}

static int DevFixture(string[] args)
{
    if (args.Length < 2) { Console.Error.WriteLine("Usage: dev-fixture <outDir>"); return 2; }
    string dir = args[1];
    Directory.CreateDirectory(dir);
    string ggpkPath = Path.Combine(dir, "Content.ggpk");
    string indexPath = Path.Combine(dir, "_.index.bin");

    var root = GgpkNode.Dir("",
        GgpkNode.Dir("shaders",
            GgpkNode.File("minimap_visibility_pixel.hlsl",
                "if (visibility_fully_revealed > 0.5f) res_color = float4(1.0f, 0.0f, 0.0f, 1.0f);\n"),
            GgpkNode.File("screenspaceambientocclusion.hlsl",
                "float4 ApplyAmbientOcclusion(PInput input) : PIXEL_RETURN_SEMANTIC\n{\n\treturn float4(0,0,0,1);\n}\n")),
        GgpkNode.File("monster.ot", "Stats\n{\n\tbase_maximum_life = 5000\n\tbase_maximum_energy_shield = 1200\n}\n"),
        GgpkNode.File("readme.txt", "Atlas synthetic fixture\n"));

    GgpkWriter.BuildNewArchive(root, ggpkPath);

    // Real synthetic bundles + index (payloads match the GGPK tree above).
    byte[] minimapBytes = System.Text.Encoding.UTF8.GetBytes(
        "if (visibility_fully_revealed > 0.5f) res_color = float4(1.0f, 0.0f, 0.0f, 1.0f);\n");
    byte[] monsterBytes = System.Text.Encoding.UTF8.GetBytes(
        "Stats\n{\n\tbase_maximum_life = 5000\n\tbase_maximum_energy_shield = 1200\n}\n");
    byte[] readmeBytes = System.Text.Encoding.UTF8.GetBytes("Atlas synthetic fixture\n");

    string shadersBundlePath = Path.Combine(dir, "shaders.bundle");
    string textBundlePath = Path.Combine(dir, "text.bundle");
    var fixtureCodec = new LzssBundleCodec();
    IReadOnlyList<BundleFileInfo> shaderRecords = BundleWriter.BuildNewBundleFile(
        shadersBundlePath, 0, new[] { ("shaders/minimap_visibility_pixel.hlsl", minimapBytes) }, fixtureCodec);
    IReadOnlyList<BundleFileInfo> textRecords = BundleWriter.BuildNewBundleFile(
        textBundlePath, 1, new[] { ("monster.ot", monsterBytes), ("readme.txt", readmeBytes) }, fixtureCodec);

    byte[] shadersBytes = File.ReadAllBytes(shadersBundlePath);
    byte[] textBytes = File.ReadAllBytes(textBundlePath);
    BundleIndexWriter.BuildNewIndexRecords(indexPath,
        new[]
        {
            ("shaders.bundle", 0L, (uint)shadersBytes.Length, BundleIndexWriter.Sha256OfBytes(shadersBytes)),
            ("text.bundle", (long)shadersBytes.Length, (uint)textBytes.Length, BundleIndexWriter.Sha256OfBytes(textBytes)),
        },
        shaderRecords.Concat(textRecords).ToList());

    Console.WriteLine(ggpkPath);
    Console.WriteLine(indexPath);
    Console.WriteLine(shadersBundlePath);
    Console.WriteLine(textBundlePath);
    return 0;
}

static int LocInfo(string[] args)
{
    LocalizationPack reference = LocalizationService.LoadEmbeddedReferencePack();
    string? langFile = GetOption(args, "--lang");
    LocalizationPack? current = langFile is not null ? LocalizationService.LoadPackFile(langFile) : null;
    var loc = new LocalizationService(reference, current);

    Console.WriteLine($"reference={reference.Name} keys={reference.Strings.Count} malformed={reference.MalformedLines}");
    if (current is not null)
    {
        Console.WriteLine($"current={current.Name} keys={current.Strings.Count} malformed={current.MalformedLines}");
        Console.WriteLine($"missingVsReference={loc.MissingVsReferenceCount} (fallback to English)");
        string sampleKey = reference.Keys.First(k => !current.Contains(k));
        Console.WriteLine($"fallback sample: {sampleKey} -> \"{loc.Get(sampleKey)}\"");
    }
    return 0;
}

static int GgpkApply(string[] args)
{
    string? outPath = GetOption(args, "--out");
    string? backupPath = GetOption(args, "--backup");
    string? manifestPath = GetOption(args, "--manifest");
    if (args.Length < 2 || outPath is null || backupPath is null || manifestPath is null)
    {
        Console.Error.WriteLine("Usage: ggpk-apply <src.ggpk> --out <patched> --backup <backup> --manifest <json> [flags]");
        return 2;
    }
    try
    {
        string? rulesFile = GetOption(args, "--rules");
        IReadOnlyList<ShaderRuleDefinition>? definitions =
            rulesFile is not null ? ShaderRuleLoader.Load(rulesFile) : null;
        var (skills, monsters) = LoadSoundCatalogs(args);
        ApplyResult result = GgpkApplier.Apply(
            args[1], SettingsFromFlags(args), outPath, backupPath, manifestPath, definitions, skills, monsters);
        Console.WriteLine($"patched: {result.PatchedArchivePath}");
        Console.WriteLine($"backup:  {result.BackupArchivePath}");
        Console.WriteLine($"manifest:{result.ManifestPath}");
        Console.WriteLine($"changes={result.Plan.BackupEntries.Count}");
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException)
    {
        Console.Error.WriteLine($"ggpk-apply failed: {ex.Message}");
        return 3;
    }
}

static int GgpkRestore(string[] args)
{
    string? backupPath = GetOption(args, "--backup");
    string? manifestPath = GetOption(args, "--manifest");
    string? outPath = GetOption(args, "--out");
    if (args.Length < 2 || backupPath is null || manifestPath is null || outPath is null)
    {
        Console.Error.WriteLine("Usage: ggpk-restore <patched.ggpk> --backup <backup> --manifest <json> --out <restored>");
        return 2;
    }
    try
    {
        PatchPlan plan = PatchPlanner.FromManifestJson(File.ReadAllText(manifestPath));
        GgpkApplier.Restore(args[1], backupPath, plan, outPath);
        Console.WriteLine($"restored: {outPath}");
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException)
    {
        Console.Error.WriteLine($"ggpk-restore failed: {ex.Message}");
        return 3;
    }
}

static List<string> GetAllOptions(string[] args, string name)
{
    var values = new List<string>();
    for (int i = 0; i + 1 < args.Length; i++)
    {
        if (args[i] == name)
            values.Add(args[i + 1]);
    }
    return values;
}

static IBundleCodec ParseCodec(string[] args)
{
    string? name = GetOption(args, "--codec");
    return name switch
    {
        null or "identity" => new IdentityBundleCodec(),
        "lzss" => new LzssBundleCodec(),
        "oodle" => new OodleBundleCodec(),
        _ => throw new ArgumentException($"Unknown codec '{name}' (expected identity|lzss|oodle)."),
    };
}

static int BundleRead(string[] args)
{
    if (args.Length < 4) { Console.Error.WriteLine("Usage: bundle-read <bundlesDir> <index.bin> <virtualPath> [--codec identity|lzss]"); return 2; }
    try
    {
        BundleIndex index = BundleIndex.Read(args[2]);
        var reader = new BundlePayloadReader(args[1], index, ParseCodec(args));
        byte[] data = reader.ReadFileBytes(args[3]);
        Console.WriteLine(System.Text.Encoding.UTF8.GetString(data));
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or ArgumentException)
    {
        Console.Error.WriteLine($"bundle-read failed: {ex.Message}");
        return 3;
    }
}

static int BundlePlan(string[] args)
{
    List<string> paths = GetAllOptions(args, "--path");
    if (args.Length < 3 || paths.Count == 0) { Console.Error.WriteLine("Usage: bundle-plan <bundlesDir> <index.bin> --path <virtualPath>... [flags]"); return 2; }
    try
    {
        BundleIndex index = BundleIndex.Read(args[2]);
        var reader = new BundlePayloadReader(args[1], index, ParseCodec(args));
        var (skills, monsters) = LoadSoundCatalogs(args);
        PatchPlan plan = PatchPlanner.PlanBundles(reader, paths, SettingsFromFlags(args),
            silentSkills: skills, silentMonsters: monsters);
        Console.WriteLine(PatchPlanner.ToManifestJson(plan));
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or ArgumentException)
    {
        Console.Error.WriteLine($"bundle-plan failed: {ex.Message}");
        return 3;
    }
}

static int BundleApply(string[] args)
{
    string? outDir = GetOption(args, "--out");
    string? backupDir = GetOption(args, "--backup");
    string? manifestPath = GetOption(args, "--manifest");
    List<string> paths = GetAllOptions(args, "--path");
    if (args.Length < 3 || outDir is null || backupDir is null || manifestPath is null || paths.Count == 0)
    {
        Console.Error.WriteLine("Usage: bundle-apply <bundlesDir> <index.bin> --path <virtualPath>... --out <dir> --backup <dir> --manifest <json> [flags]");
        return 2;
    }
    try
    {
        string? rulesFile = GetOption(args, "--rules");
        IReadOnlyList<ShaderRuleDefinition>? definitions =
            rulesFile is not null ? ShaderRuleLoader.Load(rulesFile) : null;
        var (skills, monsters) = LoadSoundCatalogs(args);
        BundleApplyResult result = BundleApplier.Apply(
            args[1], args[2], paths, SettingsFromFlags(args), outDir, backupDir, manifestPath,
            definitions, ParseCodec(args), skills, monsters);
        Console.WriteLine($"patched set: {result.OutDir}");
        Console.WriteLine($"backup:      {result.BackupDir}");
        Console.WriteLine($"manifest:    {result.ManifestPath}");
        Console.WriteLine($"changes={result.Plan.BackupEntries.Count}");
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or ArgumentException)
    {
        Console.Error.WriteLine($"bundle-apply failed: {ex.Message}");
        return 3;
    }
}

static int BundleRestore(string[] args)
{
    string? backupDir = GetOption(args, "--backup");
    string? manifestPath = GetOption(args, "--manifest");
    string? outDir = GetOption(args, "--out");
    if (args.Length < 2 || backupDir is null || manifestPath is null || outDir is null)
    {
        Console.Error.WriteLine("Usage: bundle-restore <patchedDir> --backup <dir> --manifest <json> --out <dir>");
        return 2;
    }
    try
    {
        PatchPlan plan = PatchPlanner.FromManifestJson(File.ReadAllText(manifestPath));
        BundleApplier.Restore(args[1], backupDir, plan, outDir, ParseCodec(args));
        Console.WriteLine($"restored: {outDir}");
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or ArgumentException)
    {
        Console.Error.WriteLine($"bundle-restore failed: {ex.Message}");
        return 3;
    }
}

static (ProcessMemoryReader Reader, LiveGameStateProvider Provider) OpenLive(string[] args, bool calibration = false)
{
    string? pidText = GetOption(args, "--pid");
    ProcessMemoryReader reader;
    if (pidText is not null && int.TryParse(pidText, out int pid))
        reader = ProcessMemoryReader.Attach(pid);
    else
        reader = ProcessMemoryReader.AttachByName(GetOption(args, "--process") ?? "PathOfExileSteam");

    string? offsetsPath = GetOption(args, "--offsets") ?? ResolveOffsetsPath();
    if (offsetsPath is null)
    {
        reader.Dispose();
        throw new FileNotFoundException(
            "Offsets file not found. Pass --offsets <data/offsets.json> (see agent/data/offsets.json).");
    }

    try
    {
        var offsets = OffsetsFile.Load(offsetsPath);
        if (calibration)
            offsets = offsets with { ScreenProjectionMode = "disabled" };
        byte[] image = reader.ReadModuleImage();
        var provider = new LiveGameStateProvider(reader, reader.MainModule.BaseAddress, image, offsets);
        return (reader, provider);
    }
    catch
    {
        reader.Dispose();
        throw;
    }
}

static string? ResolveOffsetsPath()
{
    string[] candidates =
    {
        Path.Combine(Directory.GetCurrentDirectory(), "data", "offsets.json"),
        Path.Combine(AppPaths.ExeDirectory(), "data", "offsets.json"),
        Path.Combine("agent", "data", "offsets.json"),
    };
    return candidates.FirstOrDefault(File.Exists);
}

static int LiveInfo(string[] args)
{
    ProcessMemoryReader? reader = null;
    try
    {
        bool calibration = args.Contains("--calibration-json");
        (reader, LiveGameStateProvider provider) = OpenLive(args, calibration);
        if (calibration)
        {
            bool stream = args.Contains("--stream");
            do
            {
                CalibrationFrame frame = provider.ReadCalibrationFrame();
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                {
                    Pid = reader.ProcessId,
                    Timestamp = DateTimeOffset.UtcNow,
                    Frame = frame,
                }));
            }
            while (stream && Console.ReadLine() == "read");
            return 0;
        }
        Console.WriteLine($"attached pid={reader.ProcessId} module={reader.MainModule.Name} base=0x{reader.MainModule.BaseAddress:X} size={reader.MainModule.Size}");
        GameSnapshot snapshot = provider.Next();
        LiveDiagnostics d = provider.LastDiagnostics!;
        Console.WriteLine($"pattern: {d.PatternUsed}");
        Console.WriteLine($"slot=0x{d.SlotAddress:X} gameStates=0x{d.GameStates:X} inGameState=0x{d.InGameState:X} areaInstance=0x{d.AreaInstance:X}");
        Console.WriteLine($"localPlayer=0x{d.LocalPlayer:X} componentListOffset=0x{d.ComponentListOffset:X} components={d.ComponentCount}");
        Console.WriteLine($"hp={d.HealthCurrent}/{d.HealthMax} ({snapshot.PlayerHealthPercent:F1}%) mp={d.ManaCurrent}/{d.ManaMax} ({snapshot.PlayerManaPercent:F1}%) es={d.EnergyShieldCurrent}/{d.EnergyShieldMax}");
        Console.WriteLine($"screenProjectionMode={provider.ScreenProjectionMode}{(provider.ScreenProjectionMode == "disabled" ? " (targets unavailable unless explicitly calibrated)" : "")}");
        Console.WriteLine($"monsters={snapshot.Monsters.Count} loot={snapshot.Loot.Count} playerLevel={snapshot.PlayerLevel} transitions={snapshot.AreaTransitions.Count} terrain={(snapshot.Terrain is { } tg ? $"{tg.Width}x{tg.Height}" : "none")}");
        foreach (MonsterInfo m in snapshot.Monsters.Take(5))
            Console.WriteLine($"  monster: {m.Name}{(m.IsBoss ? " (boss)" : "")} lvl={m.Level} dist={m.Distance} alive={m.IsAlive} hostile={m.IsHostile} hp={m.HealthCurrent}/{m.HealthMax} grid=({m.GridX},{m.GridY}) screen=({m.ScreenX},{m.ScreenY})");
        foreach (AreaTransitionInfo t in snapshot.AreaTransitions.Take(5))
            Console.WriteLine($"  transition: {t.Name} dist={t.Distance} grid=({t.GridX},{t.GridY}) screen=({t.ScreenX},{t.ScreenY})");
        foreach (LootInfo l in snapshot.Loot.Take(5))
            Console.WriteLine($"  loot: {l.Name} dist={l.Distance} screen={(l.HasScreenPosition ? $"({l.ScreenX},{l.ScreenY})" : "unavailable (pickup blocked)")}");
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or FileNotFoundException)
    {
        Console.Error.WriteLine($"live-info failed: {ex.Message}");
        return 3;
    }
    finally
    {
        reader?.Dispose();
    }
}

static int InputHover(string[] args)
{
    if (!args.Contains("--confirm"))
    {
        Console.Error.WriteLine("input-hover requires --confirm (moves the real mouse to the foreground window).");
        return 2;
    }
    string? file = GetOption(args, "--file");
    string? xs = GetOption(args, "--x");
    string? ys = GetOption(args, "--y");
    if (file is null || !File.Exists(file) || xs is null || ys is null ||
        !int.TryParse(xs, out int px) || !int.TryParse(ys, out int py))
    {
        Console.Error.WriteLine("Usage: input-hover --confirm --file <settings> --x <px> --y <px> [--screen WxH]");
        return 2;
    }
    try
    {
        AppSettings settings = SettingsStore.Load(file);
        var backend = new Win32SendInputBackend(settings);
        ScreenSize screen = ParseScreen(args);
        if (screen.Width <= 1 || screen.Height <= 1 || px < 0 || py < 0 || px >= screen.Width || py >= screen.Height)
            throw new InvalidOperationException("Hover requires explicit in-bounds pixel coordinates.");
        (int nx, int ny) = screen.Normalize(px, py);
        backend.Send(new[] { InputEvent.MouseMove(nx, ny) });
        Console.WriteLine($"hover moved to ({px},{py}) normalized=({nx},{ny}) batches={backend.BatchesSent}");
        return 0;
    }
    catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or PlatformNotSupportedException)
    {
        Console.Error.WriteLine($"input-hover aborted: {ex.Message}");
        return 3;
    }
}

static int DoctorCmd(string[] args)
{
    string settingsPath = GetOption(args, "--file") ?? AppPaths.SettingsPath();
    AppSettings settings = SettingsStore.Load(settingsPath);
    string? steamRoot = GetOption(args, "--steam-root");

    IReadOnlyList<DoctorCheck> checks = Doctor.Run(settings, settingsPath, steamRoot);
    foreach (DoctorCheck check in checks)
    {
        string tag = check.Status switch
        {
            DoctorStatus.Pass => "PASS",
            DoctorStatus.Warn => "WARN",
            _ => "FAIL",
        };
        Console.WriteLine($"[{tag}] {check.Name}: {check.Detail}");
    }
    return Doctor.HasFailures(checks) ? 1 : 0;
}

static int BundleContainerCmd(string[] args)
{
    if (args.Length < 2) { Console.Error.WriteLine("Usage: bundle-container <file.bundle.bin|_.index.bin> [--decompress]"); return 2; }
    try
    {
        (RetailBundleHeader header, IReadOnlyList<RetailDirectoryChunk> dirs) =
            RetailBundleContainer.Parse(args[1]);
        Console.WriteLine($"uncompressedSize={header.UncompressedSize} compressedPayload={header.PayloadBytes} headPayloadSize={header.HeadPayloadSize} encoder={header.EncoderType} version={header.Version}");
        Console.WriteLine($"chunks={header.ChunkCount} chunkSize={header.ChunkSize} headerSize={header.HeaderSize}");
        foreach (RetailDirectoryChunk d in dirs.Take(5))
            Console.WriteLine($"  chunk[{d.Index}] offset={d.Offset} compSize={d.Size} uncompSize={header.GetChunkUncompressedSize(d.Index)}");
        if (dirs.Count > 5)
            Console.WriteLine($"  … ({dirs.Count - 5} more)");
        if (args.Contains("--decompress"))
        {
            byte[] data = RetailBundleContainer.DecompressAll(args[1]);
            Console.WriteLine($"decompressed={data.Length} bytes sha256={BundleIndexWriter.Sha256Hex(data)}");
            Console.WriteLine($"head={Convert.ToHexString(data.AsSpan(0, Math.Min(48, data.Length))).ToLowerInvariant()}");
        }
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
    {
        Console.Error.WriteLine($"bundle-container failed: {ex.Message}");
        return 3;
    }
}

static int RetailIndexCmd(string[] args)
{
    if (args.Length < 2) { Console.Error.WriteLine("Usage: retail-index <_.index.bin> [--filter <substring>] [--limit N]"); return 2; }
    string? filter = GetOption(args, "--filter");
    int limit = int.TryParse(GetOption(args, "--limit"), out int l) && l > 0 ? l : 20;
    try
    {
        RetailBundleIndex idx = RetailBundleIndex.Read(args[1]);
        Console.WriteLine($"bundles={idx.Bundles.Count} files={idx.Files.Count} pathReps={idx.PathReps.Count} pathRepContainerBytes={idx.PathRepContainerBytes.Length}");
        IReadOnlyList<(string Path, RetailFileRecord Record)> matches = filter is null
            ? idx.FindPaths(_ => true)
            : idx.FindPaths(p => p.Contains(filter, StringComparison.OrdinalIgnoreCase));
        Console.WriteLine($"matchedPaths={matches.Count}");
        foreach ((string p, RetailFileRecord rec) in matches.Take(limit))
        {
            string bundleName = idx.Bundles[(int)rec.BundleIndex].Name;
            Console.WriteLine($"  {p}  [bundle={bundleName} off={rec.Offset} size={rec.Size}]");
        }
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
    {
        Console.Error.WriteLine($"retail-index failed: {ex.Message}");
        return 3;
    }
}

static int RetailReadCmd(string[] args)
{
    if (args.Length < 3) { Console.Error.WriteLine("Usage: retail-read <bundlesDir> <virtualPath> [--out <file>]"); return 2; }
    try
    {
        RetailBundleReader reader = RetailBundleReader.Open(args[1]);
        byte[] data = reader.ReadFileBytes(args[2]);
        string? outPath = GetOption(args, "--out");
        if (outPath is not null)
        {
            File.WriteAllBytes(outPath, data);
            Console.WriteLine($"wrote {data.Length} bytes to {outPath} (sha256={BundleIndexWriter.Sha256Hex(data)})");
            return 0;
        }
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
            Console.WriteLine(System.Text.Encoding.Unicode.GetString(data, 2, data.Length - 2));
        else
            Console.WriteLine(System.Text.Encoding.UTF8.GetString(data));
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or NotSupportedException)
    {
        Console.Error.WriteLine($"retail-read failed: {ex.Message}");
        return 3;
    }
}

static int RetailPlanCmd(string[] args)
{
    if (args.Length < 2) { Console.Error.WriteLine("Usage: retail-plan <bundlesDir> [--path <virtualPath>...] [--rules <file>] [flags]"); return 2; }
    try
    {
        RetailBundleReader reader = RetailBundleReader.Open(args[1]);
        List<string> explicitPaths = GetAllOptions(args, "--path");
        string? rulesPath = GetOption(args, "--rules");
        IReadOnlyList<ShaderRuleDefinition>? definitions = rulesPath is null ? null : ShaderRuleLoader.Load(rulesPath);
        var (skills, monsters) = LoadSoundCatalogs(args);
        PatchPlan plan = PatchPlanner.PlanRetailBundles(
            reader,
            SettingsFromFlags(args),
            explicitPaths.Count > 0 ? explicitPaths : null,
            definitions,
            skills,
            monsters);
        Console.WriteLine(PatchPlanner.ToManifestJson(plan));
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or NotSupportedException)
    {
        Console.Error.WriteLine($"retail-plan failed: {ex.Message}");
        return 3;
    }
}

static int RetailApplyCmd(string[] args)
{
    string? outDir = GetOption(args, "--out");
    string? backupDir = GetOption(args, "--backup");
    string? manifestPath = GetOption(args, "--manifest");
    if (args.Length < 2 || outDir is null || backupDir is null || manifestPath is null)
    {
        Console.Error.WriteLine("Usage: retail-apply <bundlesDir> --out <dir> --backup <dir> --manifest <json> [--path <virtualPath>...] [--rules <file>] [flags]");
        return 2;
    }
    try
    {
        RetailBundleReader reader = RetailBundleReader.Open(args[1]);
        List<string> explicitPaths = GetAllOptions(args, "--path");
        string? rulesPath = GetOption(args, "--rules");
        IReadOnlyList<ShaderRuleDefinition>? definitions = rulesPath is null ? null : ShaderRuleLoader.Load(rulesPath);
        var (skills, monsters) = LoadSoundCatalogs(args);
        AppSettings settings = SettingsFromFlags(args);
        PatchPlan plan = PatchPlanner.PlanRetailBundles(
            reader, settings, explicitPaths.Count > 0 ? explicitPaths : null, definitions, skills, monsters);
        RetailBundleApplyResult result = RetailBundleApplier.Apply(
            args[1], plan, settings, outDir, backupDir, manifestPath, definitions, silentSkills: skills, silentMonsters: monsters);
        Console.WriteLine($"patched dir:      {result.PatchedDirectory}");
        Console.WriteLine($"backup dir:       {result.BackupDirectory}");
        Console.WriteLine($"manifest:         {result.ManifestPath}");
        Console.WriteLine($"affected bundles: {result.AffectedBundles}");
        Console.WriteLine($"changes:          {result.Plan.BackupEntries.Count}");
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or NotSupportedException)
    {
        Console.Error.WriteLine($"retail-apply failed: {ex.Message}");
        return 3;
    }
}

static int RetailRestoreCmd(string[] args)
{
    string? backupDir = GetOption(args, "--backup");
    string? manifestPath = GetOption(args, "--manifest");
    string? outDir = GetOption(args, "--out");
    if (backupDir is null || manifestPath is null || outDir is null)
    {
        Console.Error.WriteLine("Usage: retail-restore --backup <dir> --manifest <json> --out <dir>");
        return 2;
    }
    try
    {
        PatchPlan plan = PatchPlanner.FromManifestJson(File.ReadAllText(manifestPath));
        RetailBundleApplier.Restore(backupDir, plan, outDir);
        Console.WriteLine($"restored: {outDir}");
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or NotSupportedException)
    {
        Console.Error.WriteLine($"retail-restore failed: {ex.Message}");
        return 3;
    }
}

static int DataInfo(string[] args)
{
    string dir = GetOption(args, "--dir") ?? "data";
    try
    {
        string dropsPath = Path.Combine(dir, "drops.json");
        string currencyPath = Path.Combine(dir, "currency.json");
        string rulesPath = Path.Combine(dir, "shader-rules.json");
        string banksPath = Path.Combine(dir, "sound-banks.json");

        DropCatalog drops = DropCatalog.Load(dropsPath);
        CurrencyTracker currency = CurrencyTracker.Load(currencyPath);
        IReadOnlyList<ShaderRuleDefinition> rules = ShaderRuleLoader.Load(rulesPath);
        SoundBankCatalog banks = SoundBankCatalog.Load(banksPath);

        Console.WriteLine($"dir={dir}");
        Console.WriteLine($"drops: {(File.Exists(dropsPath) ? "present" : "missing")}");
        Console.WriteLine($"currency entries={currency.Entries.Count}");
        Console.WriteLine($"shader rules={rules.Count}");
        Console.WriteLine($"sound banks={banks.Count}");
        return 0;
    }
    catch (InvalidDataException ex)
    {
        Console.Error.WriteLine($"data-info failed: {ex.Message}");
        return 3;
    }
}

static ScreenSize ParseScreen(string[] args)
{
    string? s = GetOption(args, "--screen");
    if (s is not null)
    {
        string[] parts = s.Split('x');
        if (parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h) && w > 0 && h > 0)
            return new ScreenSize(w, h);
    }
    return new ScreenSize(1920, 1080);
}

static int ParseTicks(string[] args, int fallback)
{
    string? t = GetOption(args, "--ticks");
    return t is not null && int.TryParse(t, out int parsed) && parsed > 0 ? parsed : fallback;
}

static AppSettings LoadOrDemoProfile(string[] args)
{
    string? file = GetOption(args, "--file");
    if (file is not null && File.Exists(file))
        return SettingsStore.Load(file);
    return new AppSettings { FlaskEnabled = true, AutolootOn = true, AutolootRadius = 50 };
}

static int InputMap(string[] args)
{
    AppSettings settings = LoadOrDemoProfile(args);
    var backend = new RecordingInputBackend();
    var sink = new InputActionSink(settings, backend, ParseScreen(args));
    new AgentLoop(settings, new MockGameStateProvider(), sink).RunTicks(ParseTicks(args, 12));

    foreach (InputEvent e in backend.Events)
        Console.WriteLine(e.Kind switch
        {
            InputEventKind.KeyDown => $"KeyDown  VK=0x{e.VirtualKey:X2}",
            InputEventKind.KeyUp => $"KeyUp    VK=0x{e.VirtualKey:X2}",
            InputEventKind.MouseMoveAbsolute => $"MouseMove nx={e.NormalizedX} ny={e.NormalizedY}",
            InputEventKind.MouseLeftDown => "MouseLeftDown",
            _ => "MouseLeftUp",
        });
    Console.WriteLine($"total events={backend.Events.Count} (dry-run, nothing sent)");
    return 0;
}

static int InputLive(string[] args)
{
    if (!args.Contains("--confirm"))
    {
        Console.Error.WriteLine("input-live requires --confirm (sends real input to the foreground window).");
        return 2;
    }
    string? file = GetOption(args, "--file");
    if (file is null || !File.Exists(file))
    {
        Console.Error.WriteLine("input-live requires --file <settings> with liveInputEnabled=true and inputTargetWindowTitle set.");
        return 2;
    }

    AppSettings settings = SettingsStore.Load(file);
    if (!args.Contains("--with-loot"))
        settings.AutolootOn = false; // flask-only by default: keyboard events only

    ProcessMemoryReader? liveReader = null;
    try
    {
        var backend = new Win32SendInputBackend(settings);
        var sink = new InputActionSink(settings, backend, ParseScreen(args));
        IGameStateProvider provider;
        if (args.Contains("--live"))
        {
            (liveReader, LiveGameStateProvider live) = OpenLive(args);
            provider = live;
        }
        else
        {
            provider = new MockGameStateProvider();
        }
        DropCatalog? drops = null;
        string? dataDir = GetOption(args, "--data-dir");
        if (dataDir is not null)
            drops = DropCatalog.Load(Path.Combine(dataDir, "drops.json"));
        var loop = new AgentLoop(settings, provider, sink, drops);
        int ticks = ParseTicks(args, 12);
        int paceMs = 0;
        string? pace = GetOption(args, "--pace-ms");
        if (pace is not null && int.TryParse(pace, out int parsedPace) && parsedPace > 0)
            paceMs = parsedPace;
        for (int t = 0; t < ticks; t++)
        {
            loop.Step(provider.Next());
            if (paceMs > 0 && t + 1 < ticks)
                Thread.Sleep(paceMs);
        }
        Console.WriteLine($"input-live done: batches={backend.BatchesSent}");
        return 0;
    }
    catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or PlatformNotSupportedException or InvalidDataException or IOException or FileNotFoundException)
    {
        Console.Error.WriteLine($"input-live aborted: {ex.Message}");
        return 3;
    }
    finally
    {
        liveReader?.Dispose();
    }
}

/// <summary>Automated live loop validator: persistent Start/Stop host against the real game.
/// Requires --confirm, settings with liveInputEnabled=true + target title, foreground game window.
/// Runs --seconds, then prints one verdict line; exit 3 if the loop stopped early (Escape/failure/stuck).</summary>
static int LiveLoop(string[] args)
{
    if (!args.Contains("--confirm"))
    {
        Console.Error.WriteLine("live-loop requires --confirm (sends real input to the foreground window).");
        return 2;
    }
    string? file = GetOption(args, "--file");
    if (file is null || !File.Exists(file))
    {
        Console.Error.WriteLine("live-loop requires --file <settings> with liveInputEnabled=true and inputTargetWindowTitle set.");
        return 2;
    }
    int seconds = 20;
    if (GetOption(args, "--seconds") is { } secText && int.TryParse(secText, out int sec) && sec > 0)
        seconds = sec;
    int moveX = 1180, moveY = 360;
    if (GetOption(args, "--move-x") is { } mxText && int.TryParse(mxText, out int mx)) moveX = mx;
    if (GetOption(args, "--move-y") is { } myText && int.TryParse(myText, out int my)) moveY = my;

    AppSettings settings = SettingsStore.Load(file);
    ProcessMemoryReader? reader = null;
    LiveGameplayHost? host = null;
    AutoRunFileLog? intentLog = null;
    try
    {
        (reader, LiveGameStateProvider provider) = OpenLive(args);
        var backend = new Win32SendInputBackend(settings);
        var first = provider.Next();
        Console.WriteLine($"live-loop: start grid=({first.PlayerGridX},{first.PlayerGridY}) hp={first.PlayerHealthPercent:F0}% monsters={first.Monsters.Count} playerLevel(memory)={first.PlayerLevel} settingsLevel={settings.CharacterLevel}");
        foreach (var m in first.Monsters.Take(6))
            Console.WriteLine($"  monster {m.Name} lvl={m.Level} alive={m.IsAlive} hostile={m.IsHostile} hp={m.HealthCurrent}/{m.HealthMax} dist={m.Distance} screen={m.ScreenX},{m.ScreenY}");
        Console.WriteLine($"live-loop: chests={first.Chests.Count} loot={first.Loot.Count} transitions={first.AreaTransitions.Count}");
        foreach (var t in first.AreaTransitions.Take(4))
            Console.WriteLine($"  transition {t.Name} dist={t.Distance} screen={t.ScreenX},{t.ScreenY} grid=({t.GridX},{t.GridY})");
        foreach (var c in first.Chests.Take(6))
            Console.WriteLine($"  chest {c.Name} open={c.IsOpen} dist={c.Distance} screen={c.ScreenX},{c.ScreenY} grid=({c.GridX},{c.GridY})");
        foreach (var l in first.Loot.Take(6))
            Console.WriteLine($"  loot {l.Name} rarity={l.Rarity} currency={l.IsCurrency} worth={l.WorthPickingUp} dist={l.Distance} screen={l.ScreenX},{l.ScreenY}");

        DropCatalog? drops = null;
        string? dropsDir = GetOption(args, "--data-dir");
        if (dropsDir is null && GetOption(args, "--offsets") is { } offsetsFile &&
            File.Exists(Path.Combine(Path.GetDirectoryName(offsetsFile) ?? ".", "drops.json")))
            dropsDir = Path.GetDirectoryName(offsetsFile);
        if (dropsDir is not null)
        {
            drops = DropCatalog.Load(Path.Combine(dropsDir, "drops.json"));
            Console.WriteLine($"live-loop: drop catalog rules={drops.Count}");
        }

        intentLog = GetOption(args, "--log-file") is { } logPath
            ? new AutoRunFileLog(logPath)
            : null;
        var logSink = new Action<string>(line =>
        {
            Console.WriteLine("  " + line);
            intentLog?.WriteLine(line);
        });
        if (intentLog is not null)
            logSink($"live-loop: intent log -> {intentLog.Path}");

        host = new LiveGameplayHost(provider, backend, settings, moveX, moveY, ParseScreen(args),
            log: logSink, drops: drops);
        host.Start();
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        bool completed = host.IsRunning;
        if (completed)
            host.Stop("Duration elapsed");
        string stopReason = host.StopReason;
        host.Shutdown();
        var last = provider.Next();
        Console.WriteLine($"live-loop verdict: completed={completed} actions={host.ActionsSent} moves={host.MovesSent} attacks={host.AttacksSent} pickups={host.PickupsSent} chests={host.ChestsSent} travels={host.TravelsSent} loopEscapes={host.Session.LoopDetections} reason='{stopReason}' endGrid=({last.PlayerGridX},{last.PlayerGridY})");
        return completed ? 0 : 3;
    }
    catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or PlatformNotSupportedException or InvalidDataException or IOException or FileNotFoundException)
    {
        Console.Error.WriteLine($"live-loop aborted: {ex.Message}");
        return 3;
    }
    finally
    {
        host?.Dispose();
        intentLog?.Dispose();
        reader?.Dispose();
    }
}

static int PathTest(string[] args)
{
    ProcessMemoryReader? reader = null;
    try
    {
        (reader, LiveGameStateProvider provider) = OpenLive(args);
        GameSnapshot snapshot = provider.Next();
        if (snapshot.Terrain is not { } terrain)
        {
            Console.Error.WriteLine("path-test failed: TerrainGrid unavailable (check terrainWalkableDataOffset / terrainBytesPerRowOffset).");
            return 3;
        }
        if (snapshot.PlayerGridX < 0 || snapshot.PlayerGridY < 0)
        {
            Console.Error.WriteLine("path-test failed: player grid unavailable.");
            return 3;
        }
        (int X, int Y) start = (snapshot.PlayerGridX, snapshot.PlayerGridY);
        int clearance = terrain.GetCellValue(start.X, start.Y);
        Console.WriteLine($"player=({start.X},{start.Y}) clearance={clearance} terrain={terrain.Width}x{terrain.Height} cam={(snapshot.Camera is not null ? "yes" : "no")}");

        (int X, int Y) goal;
        if (GetOption(args, "--goal-x") is { } gxs && GetOption(args, "--goal-y") is { } gys &&
            int.TryParse(gxs, out int gx) && int.TryParse(gys, out int gy))
        {
            goal = (gx, gy);
        }
        else if (GetOption(args, "--dx") is { } dxs && GetOption(args, "--dy") is { } dys &&
                 int.TryParse(dxs, out int dx) && int.TryParse(dys, out int dy))
        {
            goal = (start.X + dx, start.Y + dy);
        }
        else
        {
            var visited = new HashSet<(int X, int Y)> { (start.X / 10, start.Y / 10) };
            var frontier = CombatPlanner.SelectFrontierExploreStep(snapshot, visited, null, (960, 400));
            if (frontier is null)
            {
                Console.WriteLine("frontier=none (no reachable frontier cell)");
                return 3;
            }
            goal = frontier.Value.GoalGrid;
        }

        List<(int X, int Y)>? path = terrain.FindPath(start, goal, padding: 64);
        if (path is null || path.Count == 0)
        {
            Console.WriteLine($"goal=({goal.X},{goal.Y}) unreachable (or already at goal)");
        }
        else
        {
            (int X, int Y) wp = terrain.SelectLookaheadWaypoint(start, path, maxLookaheadCells: 22);
            (int X, int Y) screen = CombatPlanner.ProjectGridToPlayableScreen(snapshot.Camera, start, wp, (960, 400));
            Console.WriteLine($"goal=({goal.X},{goal.Y}) pathLen={path.Count} lookahead=({wp.X},{wp.Y}) screen=({screen.X},{screen.Y})");
        }

        var pathSet = new HashSet<(int X, int Y)>();
        if (path is not null)
        {
            foreach (var p in path)
                pathSet.Add((p.X / 2, p.Y / 2));
        }
        for (int dy = 30; dy >= -30; dy -= 2)
        {
            int y = start.Y + dy;
            var row = new System.Text.StringBuilder(64);
            for (int dx = -50; dx <= 50; dx += 2)
            {
                int x = start.X + dx;
                if (Math.Abs(dx) <= 1 && Math.Abs(dy) <= 1) row.Append('@');
                else if (Math.Abs(x - goal.X) <= 1 && Math.Abs(y - goal.Y) <= 1) row.Append('G');
                else if (pathSet.Contains((x / 2, y / 2))) row.Append('*');
                else
                {
                    int v = terrain.GetCellValue(x, y);
                    row.Append(v == 0 ? '#' : (char)('0' + Math.Min(9, v)));
                }
            }
            Console.WriteLine($"y={y,4}: {row}");
        }
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or FileNotFoundException)
    {
        Console.Error.WriteLine($"path-test failed: {ex.Message}");
        return 3;
    }
    finally
    {
        reader?.Dispose();
    }
}

static string? GetOption(string[] args, string name)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

static int ProbeLevel(string[] args)
{
    int? expected = args.Length >= 2 && int.TryParse(args[1], out int n) && n is >= 1 and <= 200 ? n : null;
    ProcessMemoryReader? reader = null;
    try
    {
        (reader, LiveGameStateProvider provider) = OpenLive(args, calibration: false);
        GameSnapshot snap = provider.Next();
        Console.WriteLine($"area='{snap.AreaName}' configuredPlayerLevel={snap.PlayerLevel}");
        var list = provider.ScanPlayerLevelCandidates(expected);
        Console.WriteLine($"candidates={list.Count}");
        foreach (PlayerLevelCandidate c in list)
            Console.WriteLine($"  {c.SourceNote}");
        return 0;
    }
    catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or FileNotFoundException)
    {
        Console.Error.WriteLine($"probe-level failed: {ex.Message}");
        return 3;
    }
    finally
    {
        reader?.Dispose();
    }
}
