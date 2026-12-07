using System.Diagnostics;
using NixSharp;
using NixSharp.Generator;

return await Cli.Run(args);

internal static class Cli
{
    private const string Help = """
        NixSharp
          init [directory] [--module | --home]
          generate [--project PATH] [--output FILE] [--verify]
          check [--flake DIRECTORY]
          build TARGET [--home] [--flake DIRECTORY]
          rebuild TARGET [--home] [--flake DIRECTORY] [--switch]
          sdk NIXPKGS_REF SYSTEM [--home-manager HOME_REF] [--output FILE]
          sdk SYSTEM --flake DIRECTORY [--home] [--configuration TARGET] [--output FILE]
          sdk SYSTEM --flake DIRECTORY --nixos-home HOST --user USER [--output FILE]

        For build and rebuild, TARGET is a NixOS host or, with --home, a standalone
        Home Manager profile. Rebuild uses the native tool and activates only with --switch.
        For sdk, select a locked flake to reuse its inputs. Select --configuration
        to include its custom modules, or --nixos-home to inspect integrated Home Manager.
        Add --verify to generate or sdk to check an existing output without replacing it.
        """;

    public static async Task<int> Run(string[] args)
    {
        if (args is ["--version"])
        {
            Console.WriteLine(typeof(NixOutput).Assembly.GetName().Version!.ToString(3));
            return 0;
        }

        if (args.Length == 0 || args is ["--help"] or ["-h"] || args.Skip(1).Contains("--help"))
        {
            Console.WriteLine(Help);
            return 0;
        }

        try
        {
            return args[0] switch
            {
                "init" => Init(Parse(args[1..], flags: ["--module", "--home"])),
                "generate" => await Generate(Parse(args[1..], options: ["--project", "--output"], flags: ["--verify"])),
                "check" => await Check(Parse(args[1..], options: ["--flake"])),
                "build" => await Build(Parse(args[1..], options: ["--flake"], flags: ["--home"])),
                "rebuild" => await Rebuild(Parse(args[1..], options: ["--flake"], flags: ["--switch", "--home"])),
                "sdk" => await GenerateSdk(Parse(args[1..],
                    options: ["--output", "--flake", "--home-manager", "--configuration", "--nixos-home", "--user"],
                    flags: ["--home", "--verify"])),
                _ => throw new ArgumentException($"Unknown command '{args[0]}'. Run nixsharp --help.")
            };
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException
            or InvalidOperationException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine($"nixsharp: {error.Message}");
            return 1;
        }
    }

    private static int Init(Arguments args)
    {
        if (args.Positionals.Count > 1 || (args.Has("--module") && args.Has("--home")))
        {
            throw new ArgumentException("Usage: nixsharp init [directory] [--module | --home]");
        }

        var directory = Path.GetFullPath(args.Positionals.SingleOrDefault() ?? ".");
        var module = args.Has("--module");
        var home = args.Has("--home");
        var project = Path.Combine(directory, "Configuration.csproj");
        var program = Path.Combine(directory, "Program.cs");
        foreach (var file in new[] { project, program })
        {
            if (File.Exists(file) || Directory.Exists(file))
            {
                throw new IOException($"'{file}' already exists. Choose a directory for the C# project.");
            }
        }

        Directory.CreateDirectory(directory);
        var version = typeof(NixOutput).Assembly.GetName().Version!.ToString(3);
        CreateFile(project, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="NixSharp" Version="{version}" />
              </ItemGroup>
            </Project>
            """ + "\n");

        try
        {
            CreateFile(program, module ? ModuleTemplate : home ? HomeTemplate : FlakeTemplate);
        }
        catch
        {
            File.Delete(project);
            throw;
        }

        Console.WriteLine($"Created configuration project in {directory}");
        Console.WriteLine(module
            ? "Run nixsharp generate --output nixsharp.nix from that directory."
            : "Run nixsharp generate from that directory.");
        return 0;
    }

    private static void CreateFile(string path, string content)
    {
        using var stream = new FileStream(path, FileMode.CreateNew);
        using var writer = new StreamWriter(stream);
        writer.Write(content);
    }

    private static readonly string ModuleTemplate = """
        using NixSharp;

        var module = new NixModule()
            .Set(NixOs.Services.OpenSsh.Enable, true)
            .Set(NixOs.Environment.SystemPackages, [Package.From("git")]);

        NixOutput.Write(args, module.Expression());
        """ + "\n";

    private static readonly string FlakeTemplate = """
        using NixSharp;

        // Container-style starter. Import your hardware and boot configuration for a physical host.
        var module = new NixModule()
            .Set(NixOs.Networking.HostName, "starter")
            .Set(NixOs.System.StateVersion, "26.05")
            .Set(NixOs.Environment.SystemPackages, [Package.From("git")])
            .SetNative(["boot", "isContainer"], Nix.Bool(true));

        var flake = new NixFlake("github:NixOS/nixpkgs/nixos-26.05")
            .AddHost("starter", "x86_64-linux", module);

        NixOutput.Write(args, flake.Expression());
        """ + "\n";

    private static readonly string HomeTemplate = """
        using NixSharp;

        var profile = new NixModule()
            .Set(Home.UserName, "alex")
            .Set(Home.HomeDirectory, "/home/alex")
            .Set(Home.StateVersion, "26.05")
            .Set(Home.GitEnabled, true);

        var flake = new NixFlake("github:NixOS/nixpkgs/nixos-26.05")
            .WithHomeManager("github:nix-community/home-manager/release-26.05")
            .AddHome("alex", "x86_64-linux", profile);

        NixOutput.Write(args, flake.Expression());
        """ + "\n";

    private static async Task<int> Generate(Arguments args)
    {
        args.RequireCount(0, "generate [--project PATH] [--output FILE] [--verify]");
        var output = Path.GetFullPath(args.Get("--output", "flake.nix"));
        var generated = HasMarker(output, NixOutput.Header);
        var temporary = TemporarySibling(output);

        try
        {
            var code = await Execute("dotnet",
                ["run", "--project", args.Get("--project", "."), "--", temporary]);
            if (code != 0)
            {
                return code;
            }

            if (!HasMarker(temporary, NixOutput.Header))
            {
                throw new IOException("The configuration project did not write Nix code. Call NixOutput.Write(args, expression).");
            }

            FinishOutput(temporary, output, NixOutput.Header, generated, args.Has("--verify"));
            return 0;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static Task<int> Check(Arguments args)
    {
        args.RequireCount(0, "check [--flake DIRECTORY]");
        return RunNix(["flake", "check", "--no-build", "--all-systems", FlakePath(args)]);
    }

    private static Task<int> Build(Arguments args)
    {
        args.RequireCount(1, "build TARGET [--home] [--flake DIRECTORY]");
        var home = args.Has("--home");
        var target = TargetName(args.Positionals[0], home);
        var output = home
            ? $"homeConfigurations.\"{target}\".activationPackage"
            : $"nixosConfigurations.\"{target}\".config.system.build.toplevel";
        return RunNix(["build", FlakePath(args) + "#" + output]);
    }

    private static Task<int> Rebuild(Arguments args)
    {
        args.RequireCount(1, "rebuild TARGET [--home] [--flake DIRECTORY] [--switch]");
        var home = args.Has("--home");
        if (!home && !OperatingSystem.IsLinux())
        {
            throw new InvalidOperationException("nixos-rebuild requires Linux.");
        }

        var target = TargetName(args.Positionals[0], home);
        return Execute(home ? "home-manager" : "nixos-rebuild",
            [args.Has("--switch") ? "switch" : "build", "--flake", FlakePath(args) + "#" + target]);
    }

    private static async Task<int> GenerateSdk(Arguments args)
    {
        var fromConfig = args.Has("--flake");
        args.RequireCount(fromConfig ? 1 : 2,
            "sdk NIXPKGS_REF SYSTEM or sdk SYSTEM --flake DIRECTORY");
        var configuration = args.Optional("--configuration");
        var nixosHome = args.Optional("--nixos-home");
        var homeUser = args.Optional("--user");
        var homeRef = args.Optional("--home-manager");
        if (!fromConfig && (configuration is not null || nixosHome is not null)
            || fromConfig && homeRef is not null
            || nixosHome is not null && configuration is not null)
        {
            throw new ArgumentException("Use --configuration or --nixos-home with --flake. Use --home-manager with an explicit Nixpkgs reference.");
        }

        if ((nixosHome is null) != (homeUser is null))
        {
            throw new ArgumentException("Select the integrated Home Manager configuration with --nixos-home HOST --user USER.");
        }

        if (!fromConfig && args.Has("--home") && homeRef is null)
        {
            throw new ArgumentException("Provide --home-manager with an immutable Home Manager reference.");
        }

        var home = args.Has("--home") || homeRef is not null || nixosHome is not null;
        const string marker = "// <auto-generated/>";
        var output = Path.GetFullPath(args.Get("--output", home ? "HomeManager.g.cs" : "Nixpkgs.g.cs"));
        var generated = HasMarker(output, marker);

        var flakeRef = args.Positionals[0];
        if (fromConfig)
        {
            using var metadata = new StringWriter();
            var status = await RunNix(["flake", "metadata", "--no-update-lock-file", "--json", FlakePath(args)], metadata);
            if (status != 0)
            {
                Console.Error.WriteLine("nixsharp: lock the configuration's flake inputs before generating its SDK.");
                return status;
            }

            using var document = System.Text.Json.JsonDocument.Parse(metadata.ToString());
            flakeRef = document.RootElement.GetProperty("url").GetString()
                ?? throw new InvalidOperationException("Nix returned no locked flake URL.");
        }

        var expression = Nix.Apply(Nix.Raw(CatalogGenerator.MetadataExpression()), Nix.Attrs(
            Nix.Bind("flakeRef", Nix.String(flakeRef)),
            Nix.Bind("fromConfig", Nix.Bool(fromConfig)),
            Nix.Bind("home", Nix.Bool(home)),
            Nix.Bind("homeRef", homeRef is null ? Nix.Null : Nix.String(homeRef)),
            Nix.Bind("configuration", configuration is null ? Nix.Null : Nix.String(configuration)),
            Nix.Bind("nixosHome", nixosHome is null ? Nix.Null : Nix.String(nixosHome)),
            Nix.Bind("homeUser", homeUser is null ? Nix.Null : Nix.String(homeUser)),
            Nix.Bind("system", Nix.String(args.Positionals[^1]))));
        using var json = new StringWriter();
        var code = await RunNix(["eval", "--json", "--expr", Nix.Render(expression)], json);
        if (code != 0)
        {
            Console.Error.WriteLine(fromConfig
                ? "nixsharp: verify the locked flake inputs and the selected configuration."
                : "nixsharp: use immutable flake references, such as full Git revisions.");
            return code;
        }

        var source = CatalogGenerator.Render(CatalogGenerator.ReadMetadata(json.ToString()));
        var temporary = TemporarySibling(output);
        try
        {
            await File.WriteAllTextAsync(temporary, source);
            FinishOutput(temporary, output, marker, generated, args.Has("--verify"));
        }
        finally
        {
            File.Delete(temporary);
        }

        return 0;
    }

    private static string TargetName(string target, bool home)
    {
        if (string.IsNullOrEmpty(target)
            || target.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not '-' and not '_'
                && !(home && ch is '@' or '.')))
        {
            throw new ArgumentException(home
                ? "A profile name may contain ASCII letters, digits, hyphens, underscores, @, and periods."
                : "A host name may contain ASCII letters, digits, hyphens, and underscores.");
        }

        return target;
    }

    private static string FlakePath(Arguments args)
    {
        var path = Path.GetFullPath(args.Get("--flake", "."));
        if (!File.Exists(Path.Combine(path, "flake.nix")))
        {
            throw new FileNotFoundException($"No flake.nix found in '{path}'. Run nixsharp generate first.");
        }

        return "path:" + string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
    }

    private static bool HasMarker(string path, string marker)
    {
        try
        {
            using var reader = File.OpenText(path);
            if (reader.ReadLine() == marker)
            {
                return true;
            }

            throw new IOException($"'{path}' is not a NixSharp-generated file. Choose a different output path.");
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    private static string TemporarySibling(string output) =>
        Path.Combine(Path.GetDirectoryName(output)!, $".nixsharp-{Guid.NewGuid():N}.tmp");

    private static void FinishOutput(string temporary, string output, string marker, bool generated, bool verify)
    {
        if (verify)
        {
            if (!generated || !File.ReadAllBytes(temporary).AsSpan().SequenceEqual(File.ReadAllBytes(output)))
            {
                throw new IOException($"'{output}' is missing or out of date. Regenerate it without --verify.");
            }

            Console.WriteLine($"Verified {output}");
            return;
        }

        var overwrite = generated && HasMarker(output, marker);
        File.Move(temporary, output, overwrite);
        Console.WriteLine($"Generated {output}");
    }

    private static Task<int> RunNix(string[] arguments, TextWriter? output = null) =>
        Execute("nix", ["--extra-experimental-features", "nix-command flakes", .. arguments], output);

    private static async Task<int> Execute(string command, string[] arguments, TextWriter? output = null)
    {
        var startInfo = new ProcessStartInfo(command)
        {
            UseShellExecute = false,
            RedirectStandardOutput = output is not null
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            throw new InvalidOperationException($"Could not start '{command}': {error.Message}", error);
        }

        if (output is not null)
        {
            await output.WriteAsync(await process.StandardOutput.ReadToEndAsync());
        }

        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            Console.Error.WriteLine($"nixsharp: {command} exited with status {process.ExitCode}.");
        }

        return process.ExitCode;
    }

    private static Arguments Parse(string[] input, string[]? options = null, string[]? flags = null)
    {
        var positionals = new List<string>();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < input.Length; i++)
        {
            var token = input[i];
            if (!token.StartsWith('-'))
            {
                positionals.Add(token);
                continue;
            }

            var isFlag = flags?.Contains(token) == true;
            var takesValue = options?.Contains(token) == true;
            if (!isFlag && !takesValue)
            {
                throw new ArgumentException($"Unexpected option '{token}'.");
            }

            if (takesValue && (i + 1 == input.Length || input[i + 1].StartsWith("--")))
            {
                throw new ArgumentException($"Missing value for '{token}'.");
            }

            if (!values.TryAdd(token, isFlag ? "" : input[++i]))
            {
                throw new ArgumentException($"Option '{token}' was specified more than once.");
            }
        }

        return new Arguments(positionals, values);
    }

    private sealed record Arguments(List<string> Positionals, Dictionary<string, string> Options)
    {
        public string Get(string name, string fallback) => Options.GetValueOrDefault(name, fallback);
        public string? Optional(string name) => Options.GetValueOrDefault(name);
        public bool Has(string name) => Options.ContainsKey(name);

        public void RequireCount(int count, string usage)
        {
            if (Positionals.Count != count)
            {
                throw new ArgumentException("Usage: nixsharp " + usage);
            }
        }
    }
}
