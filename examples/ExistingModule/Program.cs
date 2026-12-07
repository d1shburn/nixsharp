using NixSharp;

var module = new NixModule()
    .Set(NixOs.Environment.SystemPackages, [Package.From("git")])
    .Set(NixOs.Networking.UseDhcp, NixOs.Networking.UseDhcp.Value(true).Default());

NixOutput.Write(args, module.Expression());
