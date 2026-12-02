using System;
using System.IO;
using System.Threading;
using NUnit.Framework;
using YuiPhysicalAI.Avatar;

public sealed class YuiAvatarInstallRequestTests
{
    private string root;
    private string file;
    [SetUp] public void SetUp() { root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);file=Path.Combine(root,"avatar with spaces.vrm");File.WriteAllText(file,"synthetic"); }
    [TearDown] public void TearDown() { Directory.Delete(root,true); }
    [Test] public void NoArgumentDoesNothing() { Assert.IsNull(YuiAvatarInstallRequest.Parse(new[]{"app"})); }
    [Test] public void AbsoluteVrmWithSpacesIsAccepted() { Assert.AreEqual(file,YuiAvatarInstallRequest.Parse(new[]{YuiAvatarInstallRequest.Argument+file})); }
    [TestCase("relative.vrm")] [TestCase("https://example.test/a.vrm")] [TestCase("/tmp/file.exe")]
    public void InvalidSourcesAreRejected(string path) { Assert.Throws<ArgumentException>(()=>YuiAvatarInstallRequest.Parse(new[]{YuiAvatarInstallRequest.Argument+path})); }
    [Test] public void DuplicateArgumentsAreRejected() { var a=YuiAvatarInstallRequest.Argument+file;Assert.Throws<ArgumentException>(()=>YuiAvatarInstallRequest.Parse(new[]{a,a})); }
    [Test] public void MissingFileDoesNotImport() { Assert.Throws<FileNotFoundException>(()=>YuiAvatarInstallRequest.Parse(new[]{YuiAvatarInstallRequest.Argument+Path.Combine(root,"missing.vrm")})); }
    [Test] public void RepeatedInstallPreservesExistingCharacterAndIndex()
    {
        var store=new YuiAvatarLibraryStore(Path.Combine(root,"library"));var entry=store.Register(file);var before=File.ReadAllText(Path.Combine(root,"library/index.json"));
        Assert.AreEqual(entry.id,YuiAvatarInstallRequest.FindExistingCharacter(file,store.Read(),CancellationToken.None));
        Assert.AreEqual(before,File.ReadAllText(Path.Combine(root,"library/index.json")));
    }
    [Test] public void NewAppearanceDoesNotOverwriteAnUnrelatedCharacter()
    {
        var store=new YuiAvatarLibraryStore(Path.Combine(root,"library"));store.Register(file);File.WriteAllText(file,"different synthetic");
        Assert.IsNull(YuiAvatarInstallRequest.FindExistingCharacter(file,store.Read(),CancellationToken.None));
    }
    [Test] public void AmbiguousAppearanceDoesNotMergeCharacters()
    {
        var store=new YuiAvatarLibraryStore(Path.Combine(root,"library"));store.Register(file);store.Register(file);
        Assert.Throws<InvalidDataException>(()=>YuiAvatarInstallRequest.FindExistingCharacter(file,store.Read(),CancellationToken.None));
    }
    [Test] public void CancellationDoesNotSelectACharacter() { var token=new CancellationToken(true);Assert.Throws<OperationCanceledException>(()=>YuiAvatarInstallRequest.FindExistingCharacter(file,Array.Empty<YuiAvatarLibrary.Entry>(),token)); }
    [Test] public void LibraryRootSurvivesAChangedPlatformDataPath()
    {
        var old=Path.Combine(root,"first","AvatarLibrary");Directory.CreateDirectory(old);
        Assert.AreEqual(old,YuiAvatarLibraryPath.Resolve(Path.Combine(root,"later","AvatarLibrary"),old,null));
    }
    [Test] public void ExistingSelectedLibraryIsRecoveredBeforeFirstPin()
    {
        var old=Path.Combine(root,"old","AvatarLibrary");Directory.CreateDirectory(old);File.WriteAllText(Path.Combine(old,"index.json"),"{}");
        Assert.AreEqual(old,YuiAvatarLibraryPath.Resolve(Path.Combine(root,"new","AvatarLibrary"),null,Path.Combine(old,"saved.vrm")));
    }
    [Test] public void ArbitrarySourceFolderDoesNotBecomeTheLibrary()
    {
        var current=Path.Combine(root,"AvatarLibrary");Assert.AreEqual(current,YuiAvatarLibraryPath.Resolve(current,null,file));
    }
}
