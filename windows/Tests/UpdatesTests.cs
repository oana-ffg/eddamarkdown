using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using EddaMarkdown.Online;

namespace EddaMarkdown.Tests;

[TestClass]
public class UpdatesTests
{
    private const string Releases = "https://github.com/oana-ffg/eddamarkdown/releases/";
    private const string Installer = "the next installer";

    // Signed with a key that was thrown away.
    private const string Key = "CufqBXfRvvdwkji2176zZBp2X9zCPX3J0vGcS2dsYQ0=";
    private const string Hash = "091a66b507825cebf52fb230bf68015be730f1d736391fb3530c7fbf0b3ccaf3";
    private const string Newer = "{\"version\":\"1.3.0\",\"sha256\":\"" + Hash + "\"}";
    private const string NewerSignature = "5+TfV5kL+xBuVajabv99Lsf+7vDXlU7EdfO5Ou1jm2mFAmt5rEBVzXim0FZKbC9wuK+XL8oTRE3HSnw/3K/RBA==";
    private const string Same = "{\"version\":\"1.2.0\",\"sha256\":\"" + Hash + "\"}";
    private const string SameSignature = "xee+OcbwsQ8Qc3Az5SqmUX7jwxPFRmIAL0yFAcehpgyujNZ2rT+3m0qrGpdj1LcQaNBGocn9Ed/XO/4d0qoVBA==";

    private readonly TemporaryFolder folder = new();
    private readonly List<string> failures = [];

    private string Downloads => Path.Combine(folder.Location, "updates");

    private string Downloaded => Path.Combine(Downloads, "1.3.0.exe");

    [TestCleanup]
    public void RemoveFolder() => folder.Dispose();

    [TestMethod]
    public async Task ANewerVersionIsKeptUntilTheAppEnds()
    {
        var server = Server(Newer, NewerSignature, Installer);
        var updates = Create(server);
        await updates.Check();
        Assert.AreEqual("Version 1.3.0 is ready. It is installed when you close EddaMarkdown.", updates.Status);
        Assert.AreEqual(Installer, File.ReadAllText(Downloaded));
        Assert.AreEqual(3, server.Requests.Count);

        await updates.Check();
        Assert.AreEqual(3, server.Requests.Count, "One download is enough.");
        Assert.AreEqual(0, failures.Count);
    }

    [TestMethod]
    public async Task TheSameVersionIsNotDownloaded()
    {
        var server = Server(Same, SameSignature, Installer);
        var updates = Create(server);
        await updates.Check();
        Assert.AreEqual("This is the newest version.", updates.Status);
        Assert.AreEqual(2, server.Requests.Count);
        updates.Install();
        Assert.IsFalse(File.Exists(Downloaded));
    }

    [TestMethod]
    [DataRow(Newer, SameSignature, Installer)]
    [DataRow(Same, NewerSignature, Installer)]
    [DataRow(Newer, "", Installer)]
    [DataRow(Newer, "not base64", Installer)]
    [DataRow(Newer, NewerSignature, "another installer")]
    public async Task NothingElseIsKept(string feed, string signature, string installer)
    {
        var updates = Create(Server(feed, signature, installer));
        await updates.Check();
        StringAssert.StartsWith(failures.Single(), "The update failed. ");
        Assert.AreEqual(failures.Single(), updates.Status);
        Assert.IsFalse(File.Exists(Downloaded));
        updates.Install();
    }

    [TestMethod]
    public async Task WithoutAConnectionTheNextCheckTriesAgain()
    {
        var isConnected = false;
        var server = Server(Newer, NewerSignature, Installer);
        var updates = Create(new StubServer((request, body) =>
            isConnected ? server.Answer(request, body) : throw new HttpRequestException("Failed.", new IOException("No network."))));
        await updates.Check();
        Assert.AreEqual("Could not look for a new version. No network.", updates.Status);
        Assert.AreEqual(0, failures.Count);
        isConnected = true;
        await updates.Check();
        StringAssert.StartsWith(updates.Status, "Version 1.3.0 is ready.");
    }

    [TestMethod]
    public async Task AChangedInstallerIsNotStarted()
    {
        var updates = Create(Server(Newer, NewerSignature, Installer));
        await updates.Check();
        File.WriteAllText(Downloaded, "something else");
        Assert.ThrowsExactly<InvalidDataException>(updates.Install);
    }

    [TestMethod]
    public async Task AProblemOnTheServerIsShown()
    {
        var updates = Create(new StubServer((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound)));
        await updates.Check();
        StringAssert.Contains(failures.Single(), "404");
    }

    [TestMethod]
    public async Task AnUpdateThatDidNotWorkIsReportedAndTriedAgain()
    {
        await Create(Server(Newer, NewerSignature, Installer)).Check();
        var old = folder.Write("updates/1.2.0.exe", "the installer of this version");

        // Another look finds the installer.
        var again = Server(Newer, NewerSignature, Installer);
        await Create(again).Check();
        Assert.AreEqual(2, again.Requests.Count);

        var other = folder.Write("updates/1.4.0.md", "not from here");

        // The app starts again, and is still the same version.
        var updates = Create(Server(Newer, NewerSignature, Installer));
        updates.FinishLast();
        Assert.AreEqual("Version 1.3.0 could not be installed when EddaMarkdown closed.", failures.Single());
        Assert.IsFalse(File.Exists(old));
        Assert.IsTrue(File.Exists(other));
        Assert.IsFalse(File.Exists(Downloaded));
        await updates.Check();
        StringAssert.StartsWith(updates.Status, "Version 1.3.0 is ready.");
    }

    [TestMethod]
    public void TheAppHasAKey()
    {
        var updates = Updates.ForThisApp();
        Assert.AreEqual(3, updates.Current.ToString().Split('.').Length);
        Assert.IsFalse(Updates.IsInstalled);
    }

    private Updates Create(StubServer server)
    {
        var updates = new Updates(server, Convert.FromBase64String(Key), new Version(1, 2, 0), Downloads);
        updates.Failed += failures.Add;
        return updates;
    }

    private static StubServer Server(string feed, string signature, string installer) => new((request, _) =>
        request.RequestUri.AbsoluteUri switch
        {
            Releases + "latest/download/windows.json" => StubServer.Text(feed),
            Releases + "latest/download/windows.json.sig" => StubServer.Text(signature),
            Releases + "download/v1.3.0/EddaMarkdown-1.3.0-setup.exe" => StubServer.Text(installer),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });
}
