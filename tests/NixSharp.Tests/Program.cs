using System.Diagnostics;
using System.Text.Json;
using NixSharp;
using NixSharp.Generator;

var tests = new List<(string Name, Action Run)>
{
    ("Rendering is deterministic", DeterministicRendering),
    ("Attribute collisions are diagnosed", AttributeCollisions),
    ("Metadata produces typed, documented C# members", Catalog),
    ("Property assignments compose independent module snapshots", PropertyAssignments),
    ("Option encoders preserve null and validate bounds", TypedOptions)
};

if (args.Contains("--nix"))
{
    tests.Add(("Native expressions evaluate with Nix", NativeExpressions));
}

if (args.Contains("--integration"))
{
    tests.Add(("NixOS and Home Manager evaluate generated modules", SystemIntegration));
}

var failed = 0;
foreach (var (name, run) in tests)
{
    try
    {
        run();
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception error)
    {
        failed++;
        Console.Error.WriteLine($"FAIL {name}\n{error}");
    }
}

Console.WriteLine($"{tests.Count - failed}/{tests.Count} passed");
return failed == 0 ? 0 : 1;

static void DeterministicRendering()
{
    var a = new NixBinding(["nested", "a.b"], Nix.String("one"));
    var b = Nix.Bind("else", Nix.Int(-2));
    var expected = """
        {
          "else" = (-2);
          nested."a.b" = "one";
        }
        """.ReplaceLineEndings("\n") + "\n";
    Equal(expected, Nix.Render(Nix.Attrs(a, b)));
    Equal(expected, Nix.Render(Nix.Attrs(b, a)));

    var option = NixOs.Networking.HostName;
    var module = new NixModule().Import("configuration.nix").Set(option, "test");
    var snapshot = module.Expression();
    module.Set(NixOs.System.StateVersion, "26.05");
    Contains("imports = [\n    ./configuration.nix", Nix.Render(snapshot));
    Equal(false, Nix.Render(snapshot).Contains("stateVersion", StringComparison.Ordinal));
}

static void AttributeCollisions()
{
    var option = NixOs.Networking.HostName;
    try
    {
        _ = new NixModule().Set(option, "one").Set(option, "two").Expression();
        throw new Exception("Expected a duplicate definition error.");
    }
    catch (ArgumentException error)
    {
        Contains("networking.hostName", error.Message);
    }

    try
    {
        _ = Nix.Attrs(Nix.Bind("a", Nix.Attrs()), new NixBinding(["a", "b"], Nix.Bool(true)));
        throw new Exception("Expected an overlapping definition error.");
    }
    catch (ArgumentException error)
    {
        Contains("overlaps", error.Message);
    }
}

static void Catalog()
{
    var metadata = CatalogGenerator.ReadMetadata("""
        {
          "system":"x86_64-linux", "narHash":"sha256-example", "revision":"abc", "version":"26.05",
          "options":[
            {"path":["nested","read-only"],"type":"boolean","description":"An <option> & setting."},
            {"path":["nested","read_only"],"type":"package","description":""},
            {"path":["nested","read-only","path"],"type":"string matching the pattern [a-z]+","description":"Child"},
            {"path":["other"],"type":"attribute set","description":"Unsupported"},
            {"path":["limit"],"type":"null or (integer between -4 and 9 (both inclusive))","description":""},
            {"path":["label"],"type":"null or string without spaces","description":""},
            {"path":["lines"],"type":"strings concatenated with \"\\n\"","description":""},
            {"path":["dictionary"],"type":"attribute set of (null or boolean)","description":""},
            {"path":["mixed"],"type":"attribute set of (string or boolean or signed integer or floating point number)","description":""},
            {"path":["mime"],"type":"attribute set of ((list of string) or ((list of string) or string) convertible to it)","description":""},
            {"path":["dconf"],"type":"attribute set of attribute set of (GVariant value)","description":""},
            {"path":["fallback","<id>"],"type":"boolean","description":""},
            {"path":["fallback","<name>"],"type":"boolean","description":""},
            {"path":["users","<name>","enable"],"type":"boolean","description":""},
            {"path":["users","users","<name>","isNormalUser"],"type":"boolean","description":""},
            {"path":["groups","<id>","members","<name>","limit"],"type":"positive integer, meaning >0","description":""},
            {"path":["fileSystems","<name>","options"],"type":"non-empty (list of string (with check: non-empty))","description":""},
            {"path":["list","*","enable"],"type":"boolean","description":"Unsupported list index"},
            {"path":["fn","<function body>","enable"],"type":"boolean","description":"Unsupported function body"}
          ],
          "packages":["git","foo+bar","foo-bar"]
        }
        """);
    var source = CatalogGenerator.Render(metadata);
    Equal(source, CatalogGenerator.Render(metadata with
    {
        Options = metadata.Options.Reverse().ToArray(),
        Packages = metadata.Packages.Reverse().ToArray()
    }));
    Contains("An &lt;option&gt; &amp; setting.", source);
    Contains("#nullable enable", source);
    Contains("Option<bool> Value", source);
    Contains("Option<global::NixSharp.Package> ReadOnly2", source);
    Contains("Package FooBar2", source);
    Contains("Option<string> Path", source);
    Contains("Option<long?> Limit { get; } = global::NixSharp.OptionTypes.NullableValue(global::NixSharp.OptionTypes.IntRange(-4L, 9L, \"limit\"))", source);
    Contains("Option<string?> Label", source);
    Contains("Option<string> Lines", source);
    Contains("Option<bool?> At(string key)", source);
    Contains("Option<bool> Enable(string key)", source);
    Contains("class NixOsConfiguration", source);
    Contains("public AccountsSection Accounts", source);
    Contains("this[string key1] => new(module, key1)", source);
    Contains("module.Assign(global::NixSharp.Generated.Options.Users.Users2.Entry.IsNormalUser(key1), value)", source);
    Contains("public bool? this[string key1] { set =>", source);
    Contains("public global::NixSharp.NixData this[string key1] { set =>", source);
    Contains("Options.Dconf.Entry.At(key1, key2)", source);
    Contains("IReadOnlyList<string> this[string key1] { set =>", source);
    Contains("public void SetByName(string key1, bool value)", source);
    Contains("Limit(string key, string key2)", source);
    Contains("\"groups\", key, \"members\", key2, \"limit\"", source);
    Contains("Options(string key) => global::NixSharp.OptionTypes.NonEmptyListOf(global::NixSharp.OptionTypes.NonEmptyString(\"fileSystems\", key, \"options\"))", source);
    Equal(false, source.Contains("Unsupported", StringComparison.Ordinal));
    var homeSource = CatalogGenerator.Render(metadata with { Mode = "home", HomeNarHash = "sha256-home" });
    Contains("class HomeOptions", homeSource);
    Contains("class HomePackages", homeSource);
    Contains("Home Manager source hash: sha256-home", homeSource);
}

static void PropertyAssignments()
{
    var child = new NixModule();
    child.Assign(NixOs.Networking.HostName, "first");
    child.Assign(NixOs.Networking.HostName, "second");
    var host = new NixModule().Import(child);
    child.Assign(NixOs.Networking.HostName, "third");

    var rendered = Nix.Render(host.Expression());
    Contains("networking.hostName = \"second\";", rendered);
    Equal(false, rendered.Contains("\"first\"", StringComparison.Ordinal));
    Equal(false, rendered.Contains("\"third\"", StringComparison.Ordinal));
    Contains("networking.hostName = \"third\";", Nix.Render(child.Expression()));
}

static void TypedOptions()
{
    var bounded = OptionTypes.IntRange(-4, 9, "limit");
    var nullable = OptionTypes.NullableValue(bounded);
    Equal("null\n", Nix.Render(nullable.Value(null).Expression));
    Equal("(-4)\n", Nix.Render(nullable.Value(-4).Expression));
    Equal("9\n", Nix.Render(nullable.Value(9).Expression));
    try
    {
        _ = nullable.Value(10);
        throw new Exception("Expected upper bound validation.");
    }
    catch (ArgumentOutOfRangeException error)
    {
        Equal("value", error.ParamName);
    }

    var entries = OptionTypes.Attrs(OptionTypes.NullableReference(OptionTypes.String("entries")));
    var rendered = Nix.Render(entries.Define(new Dictionary<string, string?> { ["a.b"] = null, ["if"] = "value" }));
    Contains("\"a.b\" = null;", rendered);
    Contains("\"if\" = \"value\";", rendered);
}

static void NativeExpressions()
{
    using var workspace = new Workspace();
    const string literal = "literal ${builtins.abort \"bad\"} \\\r\n\tü";
    workspace.Write("file with spaces.nix", "42");
    workspace.Write("fixture.nix", Nix.Render(Nix.Attrs(
        Nix.Bind("if", Nix.String(literal)),
        Nix.Bind("arithmetic", Nix.List(Nix.Int(-1), Nix.Int(long.MinValue))),
        Nix.Bind("branch", Nix.If(Nix.Bool(true), Nix.String("selected"), Nix.Raw("throw \"bad\""))),
        Nix.Bind("function", Nix.Apply(Nix.Lambda("value", Nix.Var("value")), Nix.Int(7))),
        Nix.Bind("file", Nix.Import("file with spaces.nix")),
        Nix.Bind("native", Nix.Raw("1 + 2 # trailing comment")),
        Nix.Bind("selected", Nix.Select(Nix.Attrs(Nix.Bind("a.b", Nix.Bool(true))), "a.b")))));
    using var evaluation = JsonDocument.Parse(workspace.Nix("eval", "--json", "--file", "fixture.nix"));
    var result = evaluation.RootElement;
    Equal(literal, result.GetProperty("if").GetString());
    Equal(-1L, result.GetProperty("arithmetic")[0].GetInt64());
    Equal(long.MinValue, result.GetProperty("arithmetic")[1].GetInt64());
    Equal("selected", result.GetProperty("branch").GetString());
    Equal(7, result.GetProperty("function").GetInt32());
    Equal(42, result.GetProperty("file").GetInt32());
    Equal(3, result.GetProperty("native").GetInt32());
    Equal(true, result.GetProperty("selected").GetBoolean());

    var data = NixData.Map(new Dictionary<string, NixData>
    {
        ["dotted.key"] = 8,
        ["enabled"] = true,
        ["text"] = "${literal}",
        ["values"] = NixData.List(-1.25, 1e100, NixData.Null)
    });
    workspace.Write("data.nix", Nix.Render(Nix.Attrs(
        Nix.Bind("data", data.Expression),
        Nix.Bind("not", Nix.Not(Nix.Bool(false))),
        Nix.Bind("text", Nix.Interpolate(Nix.String("value"), "/${literal}")))));
    using var dataEvaluation = JsonDocument.Parse(workspace.Nix("eval", "--json", "--file", "data.nix"));
    var root = dataEvaluation.RootElement;
    var values = root.GetProperty("data");
    Equal(8, values.GetProperty("dotted.key").GetInt32());
    Equal(true, values.GetProperty("enabled").GetBoolean());
    Equal("${literal}", values.GetProperty("text").GetString());
    Equal(-1.25, values.GetProperty("values")[0].GetDouble());
    Equal(1e100, values.GetProperty("values")[1].GetDouble());
    Equal(JsonValueKind.Null, values.GetProperty("values")[2].ValueKind);
    Equal(true, root.GetProperty("not").GetBoolean());
    Equal("value/${literal}", root.GetProperty("text").GetString());
}

static void SystemIntegration()
{
    using var workspace = new Workspace();
    workspace.Write("fixture-assets/value", "source-tree");
    workspace.Write("native module.nix", """
        { lib, pkgs, ... }:
        {
          boot.isContainer = true;
          system.stateVersion = "26.05";
          users.users.alex.isNormalUser = true;
          networking.hostName = "native-host";
          networking.useDHCP = lib.mkDefault false;
          environment.systemPackages = [ pkgs.hello ];
        }
        """);
    var hostName = NixOs.Networking.HostName;
    var dhcp = NixOs.Networking.UseDhcp;
    var ssh = NixOs.Services.OpenSsh.Enable;
    var custom = OptionTypes.Bool("nixsharpTest", "enable");
    var symbolicName = OptionTypes.String("nixsharpTest", "name");
    var customHomeOption = OptionTypes.Bool("nixsharpHomeTest", "enable");
    var customUserOption = OptionTypes.Bool("nixsharpUserTest", "enable");
    var customHomeModule = new NixModule()
        .DeclareOptions(Nix.Attrs(new NixBinding(customHomeOption.Path, Nix.Raw("lib.mkEnableOption \"NixSharp home test\""))));
    var user = new NixModule()
        .DeclareOptions(Nix.Attrs(new NixBinding(customUserOption.Path, Nix.Raw("lib.mkEnableOption \"NixSharp user test\""))))
        .Set(customUserOption, true)
        .Set(Home.StateVersion, "26.05")
        .Set(Home.GitEnabled, true)
        .SetNative(["home", "sessionVariables", "NIXSHARP_TEST"], Nix.Raw("if inputs ? nixpkgs then \"yes\" else \"no\""));
    var integratedArgument = user.Argument("message");
    var homeMessage = OptionTypes.String("home", "sessionVariables", "NIXSHARP_MESSAGE");
    user.Set(homeMessage, homeMessage.Expression(integratedArgument));

    var host = new NixModule();
    var importPath = host.Argument("nativeModule");
    var runtimeMessage = host.Argument("runtimeMessage");
    var lines = OptionTypes.String("nixsharpTest", "lines");
    var limit = OptionTypes.NullableValue(OptionTypes.IntRange(-4, 9, "nixsharpTest", "limit"));
    var dynamicOption = OptionTypes.Bool("nixsharpTest", "entries", "a.b", "enable");
    host.Import(importPath)
        .ProvideArgument("runtimeMessage", Nix.String("late"))
        .DeclareOptions(Nix.Attrs(
            new NixBinding(["nixsharpTest", "enable"], Nix.Raw("lib.mkEnableOption \"NixSharp test\"")),
            new NixBinding(["nixsharpTest", "name"], Nix.Raw("lib.mkOption { type = lib.types.str; }")),
            new NixBinding(["nixsharpTest", "runtime"], Nix.Raw("lib.mkOption { type = lib.types.str; }")),
            new NixBinding(lines.Path, Nix.Raw("lib.mkOption { type = lib.types.separatedString \"|\"; }")),
            new NixBinding(limit.Path, Nix.Raw("lib.mkOption { type = lib.types.nullOr (lib.types.ints.between (-4) 9); }")),
            new NixBinding(["nixsharpTest", "entries"], Nix.Raw("""
                lib.mkOption {
                  type = lib.types.attrsOf (lib.types.submodule {
                    options.enable = lib.mkEnableOption "test entry";
                  });
                }
                """))))
        .Set(custom, true)
        .Set(OptionTypes.String("nixsharpTest", "runtime"), symbolicName.Expression(runtimeMessage))
        .Set(dynamicOption, true)
        .Set(limit, limit.Value(null))
        .Configure(NixModule.MkMerge(lines.Define("one"), lines.Define("two")))
        .Set(hostName, hostName.Value("ignored-by-native").Default())
        .Set(dhcp, dhcp.Value(true).Override(70))
        .Configure(NixModule.MkMerge(dhcp.Define(dhcp.Value(false).Override(80)),
            ssh.Define(ssh.Value(false).Default())))
        .ConfigureWhen(custom.Reference, ssh.Define(ssh.Value(true).Force()))
        .Set(symbolicName, hostName.Reference)
        .Overlay(Nix.Lambda("final", Nix.Lambda("prev",
            Nix.Attrs(Nix.Bind("nixsharpHello", Nix.Select(Nix.Var("prev"), "hello"))))))
        .Set(NixOs.Environment.SystemPackages, [Package.From("nixsharpHello")])
        .SetNative(["home-manager", "sharedModules"], Nix.List(customHomeModule.Expression()))
        .HomeUser("alex", user);

    var second = new NixModule().Import("native module.nix")
        .Set(hostName, hostName.Value("second-host").Force());
    var standalone = new NixModule()
        .Import(customHomeModule.Expression())
        .Set(Home.UserName, "alex")
        .Set(Home.HomeDirectory, "/home/alex")
        .Set(Home.StateVersion, "26.05")
        .Set(customHomeOption, true);
    standalone.Set(homeMessage, homeMessage.Expression(standalone.Argument("message")));
    var nixpkgs = Environment.GetEnvironmentVariable("NIXSHARP_TEST_NIXPKGS")
        ?? "github:NixOS/nixpkgs/d57af924f160a5084293c71c2043f058bd1cdb60";
    var homeManager = Environment.GetEnvironmentVariable("NIXSHARP_TEST_HOME_MANAGER")
        ?? "github:nix-community/home-manager/fd0956c99c41ae3c13a73a638f1f7e963aebc4ab";
    var flake = new NixFlake(nixpkgs).WithHomeManager(homeManager)
        .SourceInput("assets", "path:./fixture-assets")
        .AddHost("first", "x86_64-linux", host,
            [Nix.Bind("nativeModule", Nix.Path("native module.nix"))], homeManager: true,
            homeSpecialArgs: [Nix.Bind("message", Nix.Raw("builtins.readFile (inputs.assets + \"/value\")"))])
        .AddHost("second", "x86_64-linux", second)
        .AddHome("alex@standalone", "x86_64-linux", standalone, [Nix.Bind("message", Nix.String("standalone"))]);
    workspace.Write("flake.nix", Nix.Render(flake.Expression()));
    workspace.Nix("flake", "check", "--no-build", "--all-systems", "path:.");

    var config = "path:.#nixosConfigurations.first.config.";
    Equal("native-host", workspace.Nix("eval", "--raw", config + "nixsharpTest.name"));
    Equal("late", workspace.Nix("eval", "--raw", config + "nixsharpTest.runtime"));
    Equal("one|two", workspace.Nix("eval", "--raw", config + "nixsharpTest.lines"));
    Equal("null", workspace.Nix("eval", "--json", config + "nixsharpTest.limit").Trim());
    Equal(true, JsonSerializer.Deserialize<bool>(workspace.Nix("eval", "--json", config + "nixsharpTest.entries.\"a.b\".enable")));
    Equal(true, JsonSerializer.Deserialize<bool>(workspace.Nix("eval", "--json", config + "services.openssh.enable")));
    Equal(true, JsonSerializer.Deserialize<bool>(workspace.Nix("eval", "--json", config + "networking.useDHCP")));
    Equal(true, JsonSerializer.Deserialize<bool>(workspace.Nix("eval", "--json", config + "home-manager.users.alex.programs.git.enable")));
    Equal("yes", workspace.Nix("eval", "--raw", config + "home-manager.users.alex.home.sessionVariables.NIXSHARP_TEST"));
    Equal("source-tree", workspace.Nix("eval", "--raw", config + "home-manager.users.alex.home.sessionVariables.NIXSHARP_MESSAGE"));
    Equal("second-host", workspace.Nix("eval", "--raw", "path:.#nixosConfigurations.second.config.networking.hostName"));
    var homeConfig = "path:.#homeConfigurations.\"alex@standalone\".config.";
    Equal("alex", workspace.Nix("eval", "--raw", homeConfig + "home.username"));
    Equal("standalone", workspace.Nix("eval", "--raw", homeConfig + "home.sessionVariables.NIXSHARP_MESSAGE"));
    Equal(true, JsonSerializer.Deserialize<bool>(workspace.Nix("eval", "--json", homeConfig + "nixsharpHomeTest.enable")));

    using var metadata = JsonDocument.Parse(workspace.Nix("flake", "metadata", "--no-update-lock-file", "--json", "path:."));
    var flakeRef = metadata.RootElement.GetProperty("url").GetString()!;
    AssertCatalog(home: false, "first", null, "nixsharpTest", "NixSharp test");
    AssertCatalog(home: true, "alex@standalone", null, "nixsharpHomeTest", "NixSharp home test");
    AssertCatalog(home: true, null, "first", "nixsharpUserTest", "NixSharp user test");

    void AssertCatalog(bool home, string? configuration, string? nixosHome, string group, string description)
    {
        var expression = Nix.Apply(Nix.Raw(CatalogGenerator.MetadataExpression()), Nix.Attrs(
            Nix.Bind("flakeRef", Nix.String(flakeRef)),
            Nix.Bind("system", Nix.String("x86_64-linux")),
            Nix.Bind("fromConfig", Nix.Bool(true)),
            Nix.Bind("home", Nix.Bool(home)),
            Nix.Bind("configuration", configuration is null ? Nix.Null : Nix.String(configuration)),
            Nix.Bind("nixosHome", nixosHome is null ? Nix.Null : Nix.String(nixosHome)),
            Nix.Bind("homeUser", nixosHome is null ? Nix.Null : Nix.String("alex"))));
        var catalog = CatalogGenerator.ReadMetadata(workspace.Nix("eval", "--json", "--expr", Nix.Render(expression)));
        var option = catalog.Options.SingleOrDefault(option => option.Path.SequenceEqual([group, "enable"]))
            ?? throw new Exception($"Missing catalog option '{group}.enable'. Similar paths: " +
                string.Join(", ", catalog.Options.Where(option => option.Path.Contains(group))
                    .Select(option => string.Join('.', option.Path))));
        if (nixosHome is not null && !catalog.Options.Any(entry => entry.Path.SequenceEqual(customHomeOption.Path)))
        {
            throw new Exception("Missing integrated Home Manager option declared in sharedModules.");
        }

        Equal("boolean", option.Type);
        Contains(description, option.Description);
        var source = CatalogGenerator.Render(catalog);
        Contains("Option<bool> Enable", source);
        Contains(home ? "class HomeOptions" : "class Options", source);
        if (!home)
        {
            Contains("OptionTypes.Bool(\"nixsharpTest\", \"entries\", key, \"enable\")", source);
            Contains("Option<long?> Limit", source);
            Contains("Option<string> Lines", source);
        }
    }
}

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new Exception($"Expected '{expected}', got '{actual}'.");
    }
}

static void Contains(string expected, string actual)
{
    if (!actual.Contains(expected, StringComparison.Ordinal))
    {
        throw new Exception($"Expected output to contain '{expected}'.");
    }
}

sealed class Workspace : IDisposable
{
    private readonly string path = Directory.CreateTempSubdirectory("nixsharp-tests-").FullName;

    public void Write(string file, string content)
    {
        var target = Path.Combine(path, file);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, content);
    }

    public string Nix(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("nix")
        {
            WorkingDirectory = path,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in new[] { "--extra-experimental-features", "nix-command flakes" }.Concat(arguments))
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new Exception("Could not start Nix.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new Exception($"nix {string.Join(' ', arguments)} exited with {process.ExitCode}\n"
                + stderr.GetAwaiter().GetResult());
        }

        return stdout.GetAwaiter().GetResult();
    }

    public void Dispose() => Directory.Delete(path, recursive: true);
}
