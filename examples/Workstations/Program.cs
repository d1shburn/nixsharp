using NixSharp;

var ssh = NixOs.Services.OpenSsh.Enable;
var workstation = new NixModule()
    .Import("./base.nix")
    .Set(NixOs.Networking.HostName, "workstation")
    .Set(ssh, ssh.Value(true).Default())
    .ConfigureWhen(ssh.Reference, NixOs.Environment.SystemPackages.Define([Package.From("git")]))
    .HomeUser("alex", new NixModule()
        .Set(Home.StateVersion, "26.05")
        .Set(Home.GitEnabled, true));

var laptop = new NixModule()
    .Import("./base.nix")
    .Set(NixOs.Networking.HostName, "laptop");

var standaloneHome = new NixModule()
    .Set(Home.UserName, "alex")
    .Set(Home.HomeDirectory, "/home/alex")
    .Set(Home.StateVersion, "26.05")
    .Set(Home.GitEnabled, true);

var flake = new NixFlake("github:NixOS/nixpkgs/d57af924f160a5084293c71c2043f058bd1cdb60")
    .WithHomeManager("github:nix-community/home-manager/fd0956c99c41ae3c13a73a638f1f7e963aebc4ab")
    .AddHost("workstation", "x86_64-linux", workstation, homeManager: true)
    .AddHost("laptop", "x86_64-linux", laptop)
    .AddHome("alex@standalone", "x86_64-linux", standaloneHome);

NixOutput.Write(args, flake.Expression());
