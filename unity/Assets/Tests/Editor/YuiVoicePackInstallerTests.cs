using System;
using System.IO;
using System.Collections;
using UnityEngine.TestTools;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using YuiPhysicalAI.LocalAI;
namespace YuiPhysicalAI.Tests.Editor
{
    public sealed class YuiVoicePackInstallerTests
    {
        private class Http:IYuiLocalAiAssetHttpClient
        {
            public int Calls;public bool Corrupt;
            public string LastUrl;
            public Task<string> GetStringAsync(string u,CancellationToken t)=>throw new NotSupportedException();
            public Task DownloadFileAsync(string u,string p,long size,IProgress<YuiLocalAiAssetDownloadProgress> progress,CancellationToken t)
            {Calls++;LastUrl=u;File.WriteAllText(p,Corrupt?"bad":"model");return Task.CompletedTask;}
        }
        private static string Manifest(params string[] paths)
        {
            using var sha=SHA256.Create();
            var hash=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes("model"))).Replace("-", "").ToLowerInvariant();
            var files=new JArray();
            foreach(var path in paths)files.Add(new JObject{["path"]=path,["bytes"]=5,["sha256"]=hash});
            return new JObject{["version"]="test",["base_url"]="https://example.com/",["files"]=files}.ToString();
        }
        [TestCase(null)]
        [TestCase("bad")]
        public void ColdLoadClearsMarkerForMissingOrTruncatedFile(string damage)
        {
            var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
            var installed=YuiIrodoriSpeech.Root(root);
            Directory.CreateDirectory(installed);
            try {
                File.WriteAllText(Path.Combine(installed,".verified"),"test");
                if(damage!=null)File.WriteAllText(Path.Combine(installed,"model.bin"),damage);
                Assert.IsFalse(YuiVoicePackInstaller.VerifyInstalledIrodori(Manifest("model.bin"),root,false,CancellationToken.None));
                Assert.IsFalse(YuiIrodoriSpeech.IsInstalled(root));
            }finally{Directory.Delete(root,true);}
        }
        [UnityTest] public IEnumerator NativeFailureVerificationPreservesHealthyFilesAndRepairsOnlyDamagedOne()
        {
            var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
            var installed=YuiIrodoriSpeech.Root(root);
            Directory.CreateDirectory(installed);
            try {
                var manifest=Manifest("weights/a.bin","b.bin");
                var http=new Http();
                var initial=YuiVoicePackInstaller.InstallIrodoriAsync(manifest,root,http,null,CancellationToken.None);
                while(!initial.IsCompleted)yield return null;
                initial.GetAwaiter().GetResult();
                Assert.IsTrue(YuiVoicePackInstaller.VerifyInstalledIrodori(manifest,root,true,CancellationToken.None));
                File.WriteAllText(Path.Combine(installed,"b.bin"),"wrong");
                Assert.IsTrue(YuiVoicePackInstaller.VerifyInstalledIrodori(manifest,root,false,CancellationToken.None));
                Assert.Throws<OperationCanceledException>(()=>YuiVoicePackInstaller.VerifyInstalledIrodori(manifest,root,true,new CancellationToken(true)));
                Assert.IsTrue(YuiIrodoriSpeech.IsInstalled(root));
                Assert.IsFalse(YuiVoicePackInstaller.VerifyInstalledIrodori(manifest,root,true,CancellationToken.None));
                Assert.IsFalse(YuiIrodoriSpeech.IsInstalled(root));
                http.Calls=0;
                var retry=YuiVoicePackInstaller.InstallIrodoriAsync(manifest,root,http,null,CancellationToken.None);
                while(!retry.IsCompleted)yield return null;
                retry.GetAwaiter().GetResult();
                Assert.AreEqual(1,http.Calls);
                Assert.AreEqual("https://example.com/b.bin",http.LastUrl);
                Assert.IsTrue(YuiVoicePackInstaller.VerifyInstalledIrodori(manifest,root,true,CancellationToken.None));
            }finally{Directory.Delete(root,true);}
        }
        [UnityTest] public IEnumerator InterruptedSwapRestoresPreviousPackBeforeRetryFails()
        {
            var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
            var installed=YuiIrodoriSpeech.Root(root);
            Directory.CreateDirectory(installed+".previous");
            try {
                File.WriteAllText(Path.Combine(installed+".previous",".verified"),"test");
                File.WriteAllText(Path.Combine(installed+".previous","model.bin"),"model");
                var http=new Http{Corrupt=true};
                var retry=YuiVoicePackInstaller.InstallIrodoriAsync(Manifest("model.bin","extra.bin"),root,http,null,CancellationToken.None);
                while(!retry.IsCompleted)yield return null;
                Assert.IsTrue(retry.IsFaulted);
                Assert.IsInstanceOf<InvalidDataException>(retry.Exception.GetBaseException());
                Assert.AreEqual("https://example.com/extra.bin",http.LastUrl);
                Assert.IsTrue(YuiVoicePackInstaller.VerifyInstalledIrodori(Manifest("model.bin"),root,true,CancellationToken.None));
            }finally{Directory.Delete(root,true);}
        }
        [UnityTest] public IEnumerator VerifiedFilesResumeAndCorruptionDoesNotReplaceWorkingPack()
        {
            var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
            try {
                var manifest=Manifest("model.bin");
                var installed=YuiIrodoriSpeech.Root(root);Directory.CreateDirectory(installed);File.WriteAllText(Path.Combine(installed,"old"),"keep");
                var http=new Http{Corrupt=true};
                var failed=YuiVoicePackInstaller.InstallIrodoriAsync(manifest,root,http,null,CancellationToken.None);
                while(!failed.IsCompleted)yield return null;
                Assert.IsTrue(failed.IsFaulted);Assert.IsInstanceOf<InvalidDataException>(failed.Exception.GetBaseException());
                Assert.IsTrue(File.Exists(Path.Combine(installed,"old")));Assert.IsFalse(YuiIrodoriSpeech.IsInstalled(root));
                http.Corrupt=false;Directory.CreateDirectory(installed+".download");File.WriteAllText(Path.Combine(installed+".download","model.bin"),"model");
                var resumed=YuiVoicePackInstaller.InstallIrodoriAsync(manifest,root,http,null,CancellationToken.None);
                while(!resumed.IsCompleted)yield return null;
                resumed.GetAwaiter().GetResult();
                Assert.AreEqual(1,http.Calls);Assert.IsTrue(YuiIrodoriSpeech.IsInstalled(root));Assert.IsFalse(File.Exists(Path.Combine(installed,"old")));
                Assert.Throws<InvalidDataException>(()=>YuiVoicePackInstaller.SafePath(root,"../outside"));
            }finally{Directory.Delete(root,true);}
        }
    }
}
