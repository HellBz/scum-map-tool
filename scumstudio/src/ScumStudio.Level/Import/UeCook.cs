using System.ComponentModel;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using ScumStudio.Assets.Catalog;
using ScumStudio.Core.Abstractions;
using ScumStudio.Formats.Packages;
using ScumStudio.Formats.Properties;
using ScumStudio.Modding.Crafting;
using ScumStudio.Pak;
using ScumStudio.Pak.Reading;

namespace ScumStudio.Level.Import;

/// <summary>A model brought in by <see cref="UeCook.ImportAsync"/>.</summary>
/// <param name="Token">Its asset token (<c>SS_</c> + the file name).</param>
/// <param name="Mesh">Package path of its cooked static mesh, <c>/Game/ScumStudio/Imports/&lt;Token&gt;/SM_&lt;Token&gt;</c>.</param>
/// <param name="Folder">Its cooked files in the project, relative to the project folder (<see cref="Craftable.Imported"/>).</param>
/// <param name="Min">Bounds minimum in cm (the pivot is the bottom centre: Z is 0, X and Y are minus half the size).</param>
/// <param name="Max">Bounds maximum in cm.</param>
public sealed record ImportedModel(string Token, string Mesh, string Folder, Vector3 Min, Vector3 Max)
{
    /// <summary>Largest extent in metres.</summary>
    public float SizeMeters => MathF.Max(Max.X - Min.X, MathF.Max(Max.Y - Min.Y, Max.Z - Min.Z)) / 100f;

    /// <summary>Its materials that use no texture, by name: the game draws them in one flat colour (<see cref="UeCook.TextureCheck"/>).</summary>
    public IReadOnlyList<string> UntexturedMaterials { get; init; } = [];

    /// <summary>A part of it has no material in the file: the game draws that part with the engine's grey checker.</summary>
    public bool PartWithoutMaterial { get; init; }
}

/// <summary>
/// External 3D models (FBX, OBJ) as SCUM content (owner, 2026-10-09: "a list where I can add external files, for example 3D
/// tables or a new weapon"): the locally installed Unreal Engine 4.27 imports the file into a generated content-only project
/// named like the game, <c>SCUM</c>, and cooks it for WindowsNoEditor with <c>-unversioned</c> (how the owner's tree mod of
/// 2026-10-04 got stock 4.27.2 shaders to load in SCUM). The cooked mesh, materials and textures are checked here
/// (<see cref="Verify"/>) and kept in the studio project's <c>imports</c> folder; the Craftables pak carries them.
/// </summary>
public static class UeCook
{
    /// <summary>Environment variable naming the engine folder (also turns on the real-engine test).</summary>
    public const string EngineVariable = "SCUMSTUDIO_UE427";

    /// <summary>Where the Epic Games Launcher installs 4.27.</summary>
    public const string DefaultEngineDirectory = @"C:\Program Files\Epic Games\UE_4.27";

    /// <summary>Game folder of every imported model.</summary>
    public const string ImportsRoot = "/Game/ScumStudio/Imports";

    /// <summary>Folder of the cooked imports in the studio project.</summary>
    public const string ImportsFolder = "imports";

    /// <summary>File types the engine's FBX importer reads (it also reads OBJ).</summary>
    public static IReadOnlyList<string> Extensions { get; } = ["fbx", "obj"];

    /// <summary>Free space an import needs before the engine starts, on the drives of the generated project, TEMP and the engine's shared cache.</summary>
    public const long MinFreeToStart = 30L << 30;

    /// <summary>While the engine runs it is stopped when one of those drives has less than this free.</summary>
    public const long MinFreeWhileRunning = 10L << 30;

    /// <summary>... or when those drives lost more than this since the import started.</summary>
    public const long MaxJobGrowth = 50L << 30;

    /// <summary>The engine's derived-data cache (shaders, built meshes, textures) that every 4.27 project of the user shares; never cleaned here.</summary>
    public static string SharedDerivedDataCache => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UnrealEngine", "Common", "DerivedDataCache");

    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    private static readonly TimeSpan GuardInterval = TimeSpan.FromSeconds(3);

    // Every engine process is put in this job, and the shader workers it starts inherit it: when the app ends, even by a
    // crash, Windows closes the job's handle and kills them all (they would keep compiling for minutes and keep the
    // generated project's files locked). Zero where there is none.
    private static readonly Lazy<IntPtr> EngineJob = new(CreateKillOnCloseJob);

    /// <summary>The generated project: <c>%LOCALAPPDATA%\ScumStudio\ue\SCUM</c>, or <c>C:\ScumStudioUE\SCUM</c> when that path has a space.</summary>
    public static string DefaultProjectDirectory
    {
        get
        {
            var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScumStudio", "ue", "SCUM");
            return local.Contains(' ', StringComparison.Ordinal) ? @"C:\ScumStudioUE\SCUM" : local;
        }
    }

    /// <summary>
    /// The first 4.27 engine folder of <paramref name="directory"/> (the app's Settings › Unreal Engine 4.27 folder),
    /// <see cref="EngineVariable"/> and <see cref="DefaultEngineDirectory"/>; null when none.
    /// </summary>
    public static string? FindEngine(string? directory = null) => EngineCandidates(directory).FirstOrDefault(Is427);

    /// <summary>The folders <see cref="FindEngine"/> looks in, in its order.</summary>
    public static IReadOnlyList<string> EngineCandidates(string? directory = null) =>
        new[] { directory, Environment.GetEnvironmentVariable(EngineVariable), DefaultEngineDirectory }.OfType<string>()
            .Select(d => d.Trim().Trim('"')).Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>True when <paramref name="directory"/> is an Unreal Engine 4.27 folder: <c>Engine\Binaries\Win64\UE4Editor-Cmd.exe</c> and a <c>Build.version</c> of 4.27.</summary>
    public static bool Is427(string directory)
    {
        var version = Path.Combine(directory, "Engine", "Build", "Build.version");
        if (!File.Exists(EditorCmd(directory)) || !File.Exists(version))
        {
            return false;
        }

        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(version));
            return json.RootElement.GetProperty("MajorVersion").GetInt32() == 4 && json.RootElement.GetProperty("MinorVersion").GetInt32() == 27;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string EditorCmd(string engine) => Path.Combine(engine, "Engine", "Binaries", "Win64", "UE4Editor-Cmd.exe");

    /// <summary>
    /// Writes the content-only project <c>SCUM</c> into <paramref name="directory"/> (files whose text is unchanged are not
    /// touched, so <c>-iterate</c> cooks stay warm): the uproject with the Python and editor scripting plugins, the
    /// game's renderer settings (<paramref name="gameEngineIni"/>: SCUM's <c>DefaultEngine.ini</c>) so the shaders match,
    /// SM5 only, two shader workers, shaders inside the cooked materials, and the import script.
    /// </summary>
    /// <exception cref="ArgumentException">The path has a space (<c>-script=</c> breaks on spaces).</exception>
    /// <exception cref="InvalidDataException">The game's ini has no renderer settings.</exception>
    public static void WriteProject(string directory, string gameEngineIni)
    {
        if (directory.Contains(' ', StringComparison.Ordinal))
        {
            throw new ArgumentException($"The Unreal project path must not contain spaces: {directory}", nameof(directory));
        }

        void Write(string relative, string text)
        {
            var path = Path.Combine(directory, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!File.Exists(path) || File.ReadAllText(path) != text)
            {
                File.WriteAllText(path, text);
            }
        }

        Write("SCUM.uproject", """
            {
              "FileVersion": 3,
              "EngineAssociation": "4.27",
              "Description": "ScumStudio: imports 3D models and cooks them for SCUM.",
              "Plugins": [
                { "Name": "PythonScriptPlugin", "Enabled": true },
                { "Name": "EditorScriptingUtilities", "Enabled": true }
              ]
            }
            """);
        Write(Path.Combine("Config", "DefaultEngine.ini"), $"""
            [/Script/WindowsTargetPlatform.WindowsTargetSettings]
            -TargetedRHIs=PCD3D_SM5
            +TargetedRHIs=PCD3D_SM5

            [DevOptions.Shaders]
            NumUnusedShaderCompilingThreads={Math.Max(0, Environment.ProcessorCount - 2)}
            bPromptToRetryFailedShaderCompiles=False

            {RendererSection(gameEngineIni)}
            """);
        Write(Path.Combine("Config", "DefaultGame.ini"), $"""
            [/Script/UnrealEd.ProjectPackagingSettings]
            bShareMaterialShaderCode=False
            bSharedMaterialNativeLibraries=False
            bUseIoStore=False
            +DirectoriesToAlwaysCook=(Path="{ImportsRoot}")
            """);
        Write(Path.Combine("Content", "Python", "ss_import.py"), ImportScript);
    }

    /// <summary>The <c>[/Script/Engine.RendererSettings]</c> section of <paramref name="ini"/>, verbatim.</summary>
    /// <exception cref="InvalidDataException">There is none.</exception>
    public static string RendererSection(string ini)
    {
        var section = ini.Split('\n').Select(l => l.TrimEnd('\r'))
            .SkipWhile(l => l.Trim() != "[/Script/Engine.RendererSettings]")
            .TakeWhile((l, i) => i == 0 || !l.StartsWith('['))
            .ToList();
        return section.Count > 0 ? string.Join('\n', section).TrimEnd() : throw new InvalidDataException("The game's DefaultEngine.ini has no renderer settings.");
    }

    /// <summary>
    /// Imports <paramref name="sourceFile"/> (FBX or OBJ) as one static mesh with its materials and textures, cooks it, checks
    /// it and stores it in <paramref name="projectDirectory"/>/<c>imports/&lt;Token&gt;</c>. One engine job runs at a
    /// time, hidden, at below-normal priority; cancelling closes the engine, and so does the app's end. The first cook
    /// compiles shaders (minutes). <paramref name="engine"/> is the app's engine folder setting (<see cref="FindEngine"/>);
    /// <paramref name="aesKey"/> is the app's key (the key store's or the environment's when null). The disk is guarded
    /// (<see cref="EngineDiskGuard"/>), and the generated project is cleaned before and after (<see cref="Clean"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">No engine, or the engine failed (the message has its last errors).</exception>
    /// <exception cref="EngineDiskSpaceException">Too little free space to start, or the engine was stopped to keep a drive from filling up.</exception>
    /// <exception cref="InvalidDataException">The cooked files failed <see cref="Verify"/>.</exception>
    public static async Task<ImportedModel> ImportAsync(
        AssetCatalog catalog, string sourceFile, string projectDirectory, IProgressSink? progress = null,
        string? engine = null, string? ueProject = null, string? aesKey = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        engine = FindEngine(engine) ?? throw new InvalidOperationException(
            $"Unreal Engine 4.27 was not found in {string.Join(", ", EngineCandidates(engine))}; install it from the Epic Games Launcher, or set its folder in Settings › Folders › Unreal Engine 4.27 folder (or {EngineVariable}).");
        if (!File.Exists(sourceFile) || !Extensions.Contains(Path.GetExtension(sourceFile).TrimStart('.').ToLowerInvariant()))
        {
            throw new InvalidOperationException($"{sourceFile} is not an FBX or OBJ file.");
        }

        // Read from pakchunk0 itself: SCUM encrypts its ini files and the catalog drops the key once its paks are mounted.
        var pak = catalog.SourcePath is { } paks && !File.Exists(paks) ? Path.Combine(paks, "pakchunk0-WindowsNoEditor.pak") : catalog.SourcePath;
        using var source = File.Exists(pak) ? PakFileSource.OpenFile(pak, new PakFileSourceOptions { AesKey = aesKey ?? AesKeyText.FromEnvironmentOrStore() }) : null;
        var ini = source is null ? null : await source.ReadBytesAsync(catalog.ProjectName + "/Config/DefaultEngine.ini", cancellationToken).ConfigureAwait(false);
        if (ini is null)
        {
            throw new InvalidDataException("The game's DefaultEngine.ini could not be read from pakchunk0-WindowsNoEditor.pak.");
        }

        ueProject ??= DefaultProjectDirectory;
        await OneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
        // The FBX SDK unpacks embedded textures into <name>.fbm next to the file: removed afterwards when this import made it.
        var fbm = Path.ChangeExtension(Path.GetFullPath(sourceFile), ".fbm");
        var ownFbm = !Directory.Exists(fbm);
        var log = new List<string> { $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {Path.GetFullPath(sourceFile)} ({EngineDiskGuard.Gb(new FileInfo(sourceFile).Length)})" };
        try
        {
            var token = NewToken(projectDirectory, sourceFile);
            Clean(ueProject); // also what 3.6.0 kept of every earlier import (and cooked again each time)
            WriteProject(ueProject, Encoding.UTF8.GetString(ini));
            log.Add($"{token}: generated project {EngineDiskGuard.Gb(SizeOf(ueProject))} before the engine");
            var saved = Path.Combine(ueProject, "Saved");
            var guard = new EngineDiskGuard(
                [ueProject, Path.GetTempPath(), SharedDerivedDataCache],
                [Path.Combine(saved, "Cooked"), Path.Combine(saved, "Logs"), Path.Combine(saved, "Crashes"), Path.Combine(saved, "ShaderDebugInfo"), Path.Combine(ueProject, "Intermediate"),
                    Path.Combine(ueProject, "Content"), Path.Combine(ueProject, "DerivedDataCache"), SharedDerivedDataCache, Path.GetTempPath(), fbm]);
            guard.CheckStart();
            var tail = Path.Combine("ScumStudio", "Imports", token);
            var cooked = Path.Combine(ueProject, "Saved", "Cooked", "WindowsNoEditor", "SCUM", "Content", tail);
            DeleteTree(Path.Combine(ueProject, "Content", tail)); // a token used before keeps no stale materials
            DeleteTree(cooked);
            var python = Path.Combine(ueProject, "Content", "Python");
            var resultFile = Path.Combine(python, "ss_result.json");
            File.Delete(resultFile);
            var folder = ImportsRoot + "/" + token;
            await File.WriteAllTextAsync(Path.Combine(python, "ss_job.json"), JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["source"] = Path.GetFullPath(sourceFile),
                ["folder"] = folder,
                ["name"] = "SM_" + token,
                ["max_texture_size"] = 2048,
            }), cancellationToken).ConfigureAwait(false);

            var uproject = Path.Combine(ueProject, "SCUM.uproject");
            progress?.Report($"Importing {Path.GetFileName(sourceFile)} (Unreal Engine 4.27)", 0, 0);
            await RunAsync(engine, [uproject, "-run=pythonscript", "-script=" + Path.Combine(python, "ss_import.py")], progress, guard, cancellationToken).ConfigureAwait(false);
            using var result = File.Exists(resultFile)
                ? JsonDocument.Parse(await File.ReadAllTextAsync(resultFile, cancellationToken).ConfigureAwait(false))
                : throw new InvalidOperationException($"Unreal Engine imported nothing (see {Path.Combine(ueProject, "Saved", "Logs")}).");
            if (result.RootElement.TryGetProperty("error", out var error))
            {
                throw new InvalidOperationException("Unreal Engine could not import the model: " + error.GetString()?.Trim().Split('\n')[^1]);
            }

            Vector3 Read(string name) => result.RootElement.GetProperty(name).EnumerateArray().Select(e => (float)e.GetDouble()).ToArray() is [var x, var y, var z]
                ? new Vector3(x, y, z)
                : throw new InvalidDataException("The import result has no bounds.");

            progress?.Report("Cooking for SCUM (the first time compiles shaders: several minutes)", 0, 0);
            await RunAsync(engine, [uproject, "-run=cook", "-targetplatform=WindowsNoEditor", "-unversioned", "-iterate"], progress, guard, cancellationToken).ConfigureAwait(false);

            progress?.Report("Checking the cooked files", 0, 0);
            var target = Path.Combine(projectDirectory, ImportsFolder, token);
            CopyTree(cooked, Path.Combine(target, "SCUM", "Content", tail));
            var problems = Verify(target, token, catalog.PackageExists);
            if (problems.Count > 0)
            {
                DeleteTree(target);
                throw new InvalidDataException(string.Join(" ", problems));
            }

            var (untextured, defaultMaterial) = TextureCheck(target, token);
            return new ImportedModel(token, folder + "/SM_" + token, ImportsFolder + "/" + token, Read("min"), Read("max"))
            {
                UntexturedMaterials = untextured,
                PartWithoutMaterial = defaultMaterial,
            };
        }
        finally
        {
            var used = SizeOf(ueProject);
            Clean(ueProject);
            if (ownFbm)
            {
                TryDeleteTree(fbm);
            }

            log.Add($"generated project {EngineDiskGuard.Gb(used)} after the engine, {EngineDiskGuard.Gb(SizeOf(ueProject))} after cleaning");
            progress?.Report(log[^1], 0, 0);
            try
            {
                Directory.CreateDirectory(Path.Combine(ueProject, "Saved", "Logs"));
                File.WriteAllLines(Path.Combine(ueProject, "Saved", "Logs", "ScumStudio-import.log"), log); // this import's only: never grows
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // the log is a convenience; the import's result stands
            }

            OneAtATime.Release();
        }
    }

    /// <summary>
    /// Deletes what the generated project in <paramref name="directory"/> keeps for nothing between imports, as far as no
    /// file is locked: every import's assets and cooked files (the studio project has its own copy), Intermediate, crash
    /// dumps, shader dumps, temporary files and the backups of the engine's logs. The cooked engine content stays (the next
    /// cook reuses it), and so does the engine's shared cache (<see cref="SharedDerivedDataCache"/>: other projects use it).
    /// </summary>
    internal static void Clean(string directory)
    {
        foreach (var folder in new[] { "Content/ScumStudio/Imports", "Saved/Cooked/WindowsNoEditor/SCUM/Content/ScumStudio", "Intermediate", "Saved/Crashes", "Saved/ShaderDebugInfo", "Saved/Temp", "Saved/Autosaves" })
        {
            TryDeleteTree(Path.Combine([directory, .. folder.Split('/')]));
        }

        var logs = Path.Combine(directory, "Saved", "Logs");
        foreach (var backup in Directory.Exists(logs) ? Directory.EnumerateFiles(logs, "*-backup-*.log") : [])
        {
            try
            {
                File.Delete(backup);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // still open: the next import removes it
            }
        }
    }

    /// <summary>Bytes of every file below <paramref name="directory"/> (0 when there is none; links are not followed).</summary>
    public static long SizeOf(string directory)
    {
        try
        {
            return Directory.Exists(directory)
                ? new DirectoryInfo(directory).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(f => f.Length)
                : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static void TryDeleteTree(string directory)
    {
        try
        {
            DeleteTree(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // a file is still open: the next import removes it
        }
    }

    /// <summary>
    /// What is wrong with the cooked import in <paramref name="folder"/> (it holds <c>SCUM/Content/...</c>): every package
    /// must lie in <see cref="ImportsRoot"/>/<paramref name="token"/>, the mesh <c>SM_&lt;token&gt;</c> must be a
    /// StaticMesh, and every package a file imports must be native (<c>/Script</c>), one of these files, or in the game
    /// (<paramref name="inGame"/>). Empty when all is well.
    /// </summary>
    public static IReadOnlyList<string> Verify(string folder, string token, Func<string, bool> inGame)
    {
        ArgumentNullException.ThrowIfNull(inGame);
        var problems = new List<string>();
        var root = Path.Combine(folder, "SCUM", "Content");
        var own = ImportsRoot + "/" + token + "/";
        var mesh = Path.Combine(root, "ScumStudio", "Imports", token, "SM_" + token + ".uasset");
        if (!File.Exists(mesh))
        {
            problems.Add($"The cooked mesh SM_{token} is missing.");
        }

        foreach (var file in Directory.Exists(root) ? Directory.EnumerateFiles(root, "*.uasset", SearchOption.AllDirectories) : [])
        {
            var stem = file[..^".uasset".Length];
            var package = "/Game/" + Path.GetRelativePath(root, stem).Replace('\\', '/');
            if (!package.StartsWith(own, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"{package} lies outside {own}.");
                continue;
            }

            var cookedPackage = CookedPackage.Parse(File.ReadAllBytes(file), File.ReadAllBytes(stem + ".uexp"), null, package);
            foreach (var import in cookedPackage.Imports.Where(i => i.OuterIndex == 0))
            {
                var name = cookedPackage.ResolveName(import.ObjectName);
                var found = name.StartsWith("/Script/", StringComparison.Ordinal)
                    || (name.StartsWith(own, StringComparison.OrdinalIgnoreCase)
                        ? File.Exists(Path.Combine([root, .. name["/Game/".Length..].Split('/')]) + ".uasset")
                        : inGame(name));
                if (!found)
                {
                    problems.Add($"{package} needs {name}, which is neither imported nor in the game.");
                }
            }

            if (string.Equals(file, mesh, StringComparison.OrdinalIgnoreCase)
                && !Enumerable.Range(0, cookedPackage.Exports.Count).Any(i => cookedPackage.GetExportClassName(i) == "StaticMesh"))
            {
                problems.Add($"SM_{token} is not a static mesh.");
            }

            if (Enumerable.Range(0, cookedPackage.Exports.Count).Any(i => cookedPackage.GetExportClassName(i) == "Material" && !Instanced(cookedPackage, i)))
            {
                problems.Add($"{package} is not set up for instanced meshes (bUsedWithInstancedStaticMeshes): the game would draw it with its grey checker.");
            }
        }

        return problems;
    }

    /// <summary>
    /// The materials of the cooked import in <paramref name="folder"/> that are not set up for instanced static meshes: SCUM
    /// draws a built base element as an instance of the base's instanced mesh (<c>AConZBaseElement._elementClassMap</c>, SDK
    /// build 149664), and without <c>bUsedWithInstancedStaticMeshes</c> a cooked game has no shaders for that and draws the
    /// engine's grey checker. Imports made before 3.7.0 have it on none. A package this reader cannot parse is not judged.
    /// </summary>
    public static IReadOnlyList<string> UninstancedMaterials(string folder, string token)
    {
        var own = ImportsRoot + "/" + token + "/";
        return Parsed(folder)
            .Where(p => p.Package.StartsWith(own, StringComparison.OrdinalIgnoreCase)
                && Enumerable.Range(0, p.Cooked.Exports.Count).Any(i => p.Cooked.GetExportClassName(i) == "Material" && !Instanced(p.Cooked, i)))
            .Select(p => p.Package)
            .ToList();
    }

    /// <summary>
    /// What the game draws flat or grey in the cooked import in <paramref name="folder"/>: its materials that use no texture,
    /// by name (one flat colour: the file's textures did not come in), and whether its mesh draws a part with the engine's
    /// default material (a part without a material in the file: the grey checker).
    /// </summary>
    public static (IReadOnlyList<string> Untextured, bool DefaultMaterial) TextureCheck(string folder, string token)
    {
        var own = ImportsRoot + "/" + token + "/";
        var untextured = new List<string>();
        var defaultMaterial = false;
        foreach (var (package, cooked) in Parsed(folder).Where(p => p.Package.StartsWith(own, StringComparison.OrdinalIgnoreCase)))
        {
            var classes = Enumerable.Range(0, cooked.Exports.Count).Select(cooked.GetExportClassName).ToList();
            if (classes.Contains("Material") && !cooked.Imports.Any(i => cooked.ResolveName(i.ClassName).StartsWith("Texture", StringComparison.Ordinal)))
            {
                untextured.Add(package[(package.LastIndexOf('/') + 1)..]);
            }

            defaultMaterial |= classes.Contains("StaticMesh")
                && cooked.Imports.Any(i => i.OuterIndex == 0 && cooked.ResolveName(i.ObjectName) is "/Engine/EngineMaterials/WorldGridMaterial" or "/Engine/EngineMaterials/DefaultMaterial");
        }

        return (untextured, defaultMaterial);
    }

    private static bool Instanced(CookedPackage package, int export)
    {
        try
        {
            return package.ReadProperties(export).Find("bUsedWithInstancedStaticMeshes")?.Value is BoolValue { Value: true };
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or NotSupportedException)
        {
            return true; // not readable here: not judged
        }
    }

    /// <summary>Every package below <paramref name="folder"/>/<c>SCUM/Content</c> this reader can parse, with its game path.</summary>
    private static IEnumerable<(string Package, CookedPackage Cooked)> Parsed(string folder)
    {
        var root = Path.Combine(folder, "SCUM", "Content");
        foreach (var file in Directory.Exists(root) ? Directory.EnumerateFiles(root, "*.uasset", SearchOption.AllDirectories) : [])
        {
            var stem = file[..^".uasset".Length];
            var package = "/Game/" + Path.GetRelativePath(root, stem).Replace('\\', '/');
            CookedPackage? cooked;
            try
            {
                cooked = CookedPackage.Parse(File.ReadAllBytes(file), File.ReadAllBytes(stem + ".uexp"), null, package);
            }
            catch (Exception ex) when (ex is FormatException or InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or OverflowException)
            {
                cooked = null; // a stand-in or a broken file: Verify reports what it must
            }

            if (cooked is not null)
            {
                yield return (package, cooked);
            }
        }
    }

    /// <summary>
    /// How many textures a binary FBX file carries inside, and their bytes: its <c>Content</c> records (a node name of 7
    /// letters, then raw bytes: 'R' and a 32-bit length), read in chunks of <paramref name="chunkBytes"/>. Zero for an OBJ or
    /// a text FBX. For the warning before a big file is imported.
    /// </summary>
    public static (int Count, long Bytes) EmbeddedMedia(string file, int chunkBytes = 1 << 24)
    {
        ReadOnlySpan<byte> marker = [7, (byte)'C', (byte)'o', (byte)'n', (byte)'t', (byte)'e', (byte)'n', (byte)'t', (byte)'R'];
        var tail = marker.Length + 4;
        var buffer = new byte[Math.Max(chunkBytes, 2 * tail)];
        var (count, bytes, keep) = (0, 0L, 0);
        using var stream = File.OpenRead(file);
        for (int read; (read = stream.Read(buffer, keep, buffer.Length - keep)) > 0;)
        {
            var span = buffer.AsSpan(0, keep + read);
            var at = 0;
            for (int hit; (hit = span[at..].IndexOf(marker)) >= 0 && at + hit + tail <= span.Length; at += hit + tail)
            {
                var length = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(span[(at + hit + marker.Length)..]);
                (count, bytes) = length > 0 ? (count + 1, bytes + length) : (count, bytes);
            }

            // A record cut by the end of this chunk is read again with the next one.
            var from = Math.Max(at, span.Length - tail + 1);
            keep = span.Length - from;
            span[from..].CopyTo(buffer);
        }

        return (count, bytes);
    }

    /// <summary>Copies every file below <paramref name="from"/> to the same place below <paramref name="to"/>.</summary>
    public static void CopyTree(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static void DeleteTree(string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// <c>SS_</c> + the file name (<see cref="CraftablesFile.NewTokenFor"/>), then <c>_v2</c>, <c>_v3</c> … when the project
    /// already has an import of that name in any case (package names are): never '_' and a number at the end, which UE would
    /// cook as a numbered FName.
    /// </summary>
    internal static string NewToken(string projectDirectory, string sourceFile)
    {
        var imports = new DirectoryInfo(Path.Combine(projectDirectory, ImportsFolder));
        var taken = (imports.Exists ? imports.EnumerateDirectories().Select(d => d.Name) : []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stem = CraftablesFile.NewTokenFor(Path.GetFileNameWithoutExtension(sourceFile), []);
        var token = stem;
        for (var n = 2; taken.Contains(token); n++)
        {
            token = $"{stem}_v{n}";
        }

        return token;
    }

    /// <summary>Runs the editor commandlet hidden at below-normal priority under <paramref name="guard"/>; its log lines go to <paramref name="progress"/>.</summary>
    private static async Task RunAsync(string engine, IReadOnlyList<string> arguments, IProgressSink? progress, EngineDiskGuard guard, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(EditorCmd(engine))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments.Concat(["-unattended", "-nopause", "-nosplash", "-NullRHI", "-stdout", "-FullStdOutLogOutput", "-UTF8Output"]))
        {
            info.ArgumentList.Add(argument);
        }

        await RunHiddenAsync(info, progress, cancellationToken, guard).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs <paramref name="info"/> (output redirected) in the engine job at below-normal priority, its lines to
    /// <paramref name="progress"/>; cancelling kills it with every process it started, and so does <paramref name="guard"/>
    /// (checked every <paramref name="every"/>, 3 s by default) when a drive is filling up.
    /// </summary>
    /// <exception cref="InvalidOperationException">It stopped with an exit code other than 0.</exception>
    /// <exception cref="EngineDiskSpaceException">The guard stopped it.</exception>
    internal static async Task RunHiddenAsync(ProcessStartInfo info, IProgressSink? progress, CancellationToken cancellationToken, EngineDiskGuard? guard = null, TimeSpan? every = null)
    {
        var errors = new List<string>();
        void Line(object sender, DataReceivedEventArgs e)
        {
            if (e.Data?.Trim() is { Length: > 0 } line)
            {
                progress?.Report(line, 0, 0);
                if (line.Contains("Error:", StringComparison.Ordinal))
                {
                    lock (errors)
                    {
                        errors.Add(line);
                    }
                }
            }
        }

        using var process = new Process { StartInfo = info };
        process.OutputDataReceived += Line;
        process.ErrorDataReceived += Line;
        process.Start();
        if (EngineJob.Value != IntPtr.Zero)
        {
            AssignProcessToJobObject(EngineJob.Value, process.Handle);
        }

        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // it already ended
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var exit = process.WaitForExitAsync(cancellationToken);
        try
        {
            while (guard is not null && !exit.IsCompleted)
            {
                await Task.WhenAny(exit, Task.Delay(every ?? GuardInterval, CancellationToken.None)).ConfigureAwait(false);
                if (!exit.IsCompleted && guard.Check() is { } full)
                {
                    Kill(process);
                    throw full;
                }
            }

            await exit.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            throw;
        }

        if (process.ExitCode != 0)
        {
            // WaitForExitAsync has read the output to its end: no more lines arrive.
            throw new InvalidOperationException($"Unreal Engine stopped with code {process.ExitCode}. {string.Join(" ", errors.TakeLast(3))}");
        }
    }

    /// <summary>Kills <paramref name="process"/> with the shader workers it started and waits a little for them to end (their files are cleaned next).</summary>
    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(10_000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or AggregateException or Win32Exception)
        {
            // it already ended, or a worker could not be stopped (the job ends it with the app): still stopped
        }
    }

    /// <summary>
    /// True when <paramref name="process"/> is in the engine job (tests). A process that ended since it was listed, or that
    /// this one may not open, is not in it (a test lists every PING of the PC: one ending meanwhile threw "has exited").
    /// </summary>
    internal static bool InEngineJob(Process process)
    {
        if (EngineJob.Value == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            return IsProcessInJob(process.Handle, EngineJob.Value, out var inJob) && inJob;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    private static IntPtr CreateKillOnCloseJob()
    {
        if (!OperatingSystem.IsWindows())
        {
            return IntPtr.Zero;
        }

        var job = CreateJobObject(IntPtr.Zero, null);
        var limits = new JobObjectExtendedLimitInformation { BasicLimitInformation = new() { LimitFlags = 0x2000 } }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        return job != IntPtr.Zero && SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>()) ? job : IntPtr.Zero;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JobObjectExtendedLimitInformation info, uint length);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessInJob(IntPtr process, IntPtr job, [MarshalAs(UnmanagedType.Bool)] out bool result);

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    /// <summary>
    /// The import script (run by <c>-run=pythonscript</c>): reads <c>ss_job.json</c>, imports the file with the FBX importer as
    /// one combined static mesh (an OBJ turned from Y-up to Z-up), first the geometry alone to measure it, then everything
    /// shifted so the pivot is the bottom centre (4.27 Python has no pivot call), turns on complex-as-simple collision
    /// (players can walk in and under it), caps the textures, sets every material up for instanced static meshes (built base
    /// elements are drawn so: without it the game draws its grey checker) and spline meshes (the Map's bend), and writes
    /// <c>ss_result.json</c> (bounds, or the error). No lightmap UVs: SCUM has no static lighting (<c>r.AllowStaticLighting=False</c>).
    /// </summary>
    private const string ImportScript = """
        # ScumStudio import script, written by UeCook.WriteProject (do not edit: it is rewritten).
        import json
        import os
        import traceback
        import unreal

        HERE = os.path.join(unreal.Paths.convert_relative_path_to_full(unreal.Paths.project_content_dir()), 'Python')


        def try_set(owner, name, value):
            # Settings that only save time: an engine without one goes on without it.
            try:
                owner.set_editor_property(name, value)
            except Exception:
                unreal.log_warning('ScumStudio: this engine has no ' + name)


        def import_mesh(job, offset, measure):
            ui = unreal.FbxImportUI()
            ui.set_editor_property('import_mesh', True)
            ui.set_editor_property('import_as_skeletal', False)
            ui.set_editor_property('import_animations', False)
            # Measuring needs the geometry alone: no materials, textures, collision or distance field built twice.
            ui.set_editor_property('import_materials', not measure)
            ui.set_editor_property('import_textures', not measure)
            ui.set_editor_property('automated_import_should_detect_type', False)
            ui.set_editor_property('mesh_type_to_import', unreal.FBXImportType.FBXIT_STATIC_MESH)
            data = ui.get_editor_property('static_mesh_import_data')
            data.set_editor_property('combine_meshes', True)
            data.set_editor_property('auto_generate_collision', not measure)
            data.set_editor_property('import_translation', offset)
            try_set(data, 'generate_lightmap_u_vs', False)
            if measure:
                try_set(data, 'distance_field_resolution_scale', 0.0)
            if job['source'].lower().endswith('.obj'):
                # The FBX importer reads OBJ files Z-up; they are Y-up (Blender, 3ds Max and most tools write them so).
                data.set_editor_property('import_rotation', unreal.Rotator(roll=90.0, pitch=0.0, yaw=0.0))
            task = unreal.AssetImportTask()
            task.set_editor_property('filename', job['source'])
            task.set_editor_property('destination_path', job['folder'])
            task.set_editor_property('destination_name', job['name'])
            task.set_editor_property('replace_existing', True)
            task.set_editor_property('automated', True)
            task.set_editor_property('save', True)
            task.set_editor_property('options', ui)
            unreal.AssetToolsHelpers.get_asset_tools().import_asset_tasks([task])
            return unreal.EditorAssetLibrary.load_asset(job['folder'] + '/' + job['name'])


        def run(job):
            mesh = import_mesh(job, unreal.Vector(0, 0, 0), True)
            if not isinstance(mesh, unreal.StaticMesh):
                raise RuntimeError('The file holds no static mesh.')
            box = mesh.get_bounding_box()
            offset = unreal.Vector(-(box.min.x + box.max.x) / 2, -(box.min.y + box.max.y) / 2, -box.min.z)
            unreal.EditorAssetLibrary.delete_asset(job['folder'] + '/' + job['name'])
            mesh = import_mesh(job, offset, False)
            mesh.get_editor_property('body_setup').set_editor_property('collision_trace_flag', unreal.CollisionTraceFlag.CTF_USE_COMPLEX_AS_SIMPLE)
            for path in unreal.EditorAssetLibrary.list_assets(job['folder'], True, False):
                asset = unreal.EditorAssetLibrary.load_asset(path)
                if isinstance(asset, unreal.Texture2D):
                    asset.set_editor_property('max_texture_size', job['max_texture_size'])
                elif isinstance(asset, unreal.Material):
                    # SCUM draws a built base element as an instance of the base's instanced mesh: a cooked game has no
                    # shaders for a material without this usage and draws the engine's grey checker instead.
                    asset.set_editor_property('used_with_instanced_static_meshes', True)
                    # The Map's bend draws a placed model as a spline mesh (without this usage the export keeps it straight).
                    asset.set_editor_property('used_with_spline_meshes', True)
            # The task saves only the mesh: the materials and textures it made are saved here, or the cook loses them.
            unreal.EditorAssetLibrary.save_directory(job['folder'], False, True)
            box = mesh.get_bounding_box()
            return {'mesh': mesh.get_path_name(), 'min': [box.min.x, box.min.y, box.min.z], 'max': [box.max.x, box.max.y, box.max.z]}


        try:
            with open(os.path.join(HERE, 'ss_job.json'), encoding='utf-8') as f:
                result = run(json.load(f))
        except Exception:
            result = {'error': traceback.format_exc()}
        with open(os.path.join(HERE, 'ss_result.json'), 'w', encoding='utf-8') as f:
            json.dump(result, f)
        """;
}
