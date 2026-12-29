using Xunit;

namespace GDSB.Infrastructure.Tests
{
    // Os caminhos são os que "readlink /proc/self/fd/N" devolve no Android.
    public sealed class SharedStoragePathTests
    {
        [Theory]
        [InlineData("/storage/emulated/0/Download/cofre.gdsbx")]
        [InlineData("/mnt/user/0/emulated/0/Download/cofre.gdsbx")]
        [InlineData("/mnt/pass_through/0/emulated/0/Download/cofre.gdsbx")]
        [InlineData("/mnt/installer/0/emulated/0/Download/cofre.gdsbx")]
        [InlineData("/mnt/androidwritable/0/emulated/0/Download/cofre.gdsbx")]
        [InlineData("/data/media/0/Download/cofre.gdsbx")]
        public void EveryWayIntoTheInternalStorage_IsTheSamePlace(string path)
        {
            Assert.Equal("/storage/emulated/0/Download/cofre.gdsbx", SharedStoragePath.Normalize(path));
            Assert.True(SharedStoragePath.AreSame(path, "/storage/emulated/0/Download/cofre.gdsbx"));
        }

        [Theory]
        [InlineData("/storage/1234-ABCD/Cofres/cofre (1).gdsbx")]
        [InlineData("/mnt/user/0/1234-ABCD/Cofres/cofre (1).gdsbx")]
        [InlineData("/mnt/media_rw/1234-ABCD/Cofres/cofre (1).gdsbx")]
        public void EveryWayIntoACard_IsTheSamePlace(string path)
        {
            Assert.Equal("/storage/1234-ABCD/Cofres/cofre (1).gdsbx", SharedStoragePath.Normalize(path));
            Assert.True(SharedStoragePath.AreSame(path, "/storage/1234-ABCD/Cofres/cofre (1).gdsbx"));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("storage/emulated/0/cofre.gdsbx")]
        [InlineData("/storage/emulated/0/Download/../cofre.gdsbx")]
        [InlineData("/storage/emulated/0/./cofre.gdsbx")]
        [InlineData("/storage/emulated/0//cofre.gdsbx")]
        [InlineData("/storage/emulated/0/Download/")]
        [InlineData("/storage/emulated/0/cofre.gdsbx (deleted)")]
        [InlineData("pipe:[123456]")]
        [InlineData("socket:[123456]")]
        [InlineData("/dev/null")]
        [InlineData("/dev/ashmem")]
        [InlineData("/data/user/0/com.google.android.apps.docs/cache/cofre.gdsbx")]
        [InlineData("/data/data/com.google.android.apps.docs/cache/cofre.gdsbx")]
        [InlineData("/")]
        [InlineData("/storage")]
        [InlineData("/storage/emulated")]
        [InlineData("/storage/emulated/0")]
        [InlineData("/storage/emulated/0/")]
        [InlineData("/storage/1234-ABCD")]
        [InlineData("/data/media/0")]
        [InlineData("/mnt/user/0/emulated/0")]
        [InlineData("/mnt/user/0/1234-ABCD")]
        [InlineData("/mnt/media_rw/1234-ABCD")]
        [InlineData("/storage/emulated/legacy/cofre.gdsbx")]
        [InlineData("/storage/self/primary/cofre.gdsbx")]
        [InlineData("/storage/1234-ABCG/cofre.gdsbx")]
        [InlineData("/storage/12345ABCD/cofre.gdsbx")]
        [InlineData("/mnt/media_rw/emulated/0/cofre.gdsbx")]
        [InlineData("/mnt/user/x/emulated/0/cofre.gdsbx")]
        [InlineData("/data/media/obb/cofre.gdsbx")]
        [InlineData("/STORAGE/emulated/0/cofre.gdsbx")]
        public void WhatIsNotSurelyAFileInTheSharedStorage_IsNotRecognized(string? path)
        {
            const string Known = "/storage/emulated/0/cofre.gdsbx";

            Assert.Null(SharedStoragePath.Normalize(path));
            Assert.Null(SharedStoragePath.AreSame(path, Known));
            Assert.Null(SharedStoragePath.AreSame(Known, path));
            Assert.Null(SharedStoragePath.AreSame(path, path));
        }

        [Theory]
        [InlineData("/storage/emulated/0/Download/Cofre.gdsbx", "/data/media/0/download/COFRE.GDSBX", true)]
        [InlineData("/storage/1234-ABCD/cofre.gdsbx", "/mnt/media_rw/1234-abcd/cofre.gdsbx", true)]
        [InlineData("/storage/emulated/0/cofre.gdsbx", "/storage/emulated/10/cofre.gdsbx", false)]
        [InlineData("/data/media/0/cofre.gdsbx", "/data/media/10/cofre.gdsbx", false)]
        [InlineData("/storage/emulated/0/cofre.gdsbx", "/storage/1234-ABCD/cofre.gdsbx", false)]
        [InlineData("/storage/1234-ABCD/cofre.gdsbx", "/storage/1234-ABCE/cofre.gdsbx", false)]
        [InlineData("/storage/emulated/0/Download/cofre.gdsbx", "/data/media/0/Download/cofre (1).gdsbx", false)]
        [InlineData("/storage/emulated/0/Download/cofre.gdsbx", "/data/media/0/Documents/cofre.gdsbx", false)]
        public void TwoRecognizedPaths_AreComparedIgnoringCase(string first, string second, bool expected)
        {
            Assert.Equal(expected, SharedStoragePath.AreSame(first, second));
            Assert.Equal(expected, SharedStoragePath.AreSame(second, first));
        }

        // \u00F3 é o "ó" num caractere só; o\u0301 é o mesmo "ó" com o acento combinante.
        [Theory]
        [InlineData("c\u00F3pia.gdsbx", "co\u0301pia.gdsbx", null)]
        [InlineData("C\u00D3PIA.gdsbx", "co\u0301pia.gdsbx", null)]
        [InlineData("c\u00F3pia.gdsbx", "C\u00D3PIA.gdsbx", true)]
        [InlineData("co\u0301pia.gdsbx", "CO\u0301PIA.gdsbx", true)]
        [InlineData("c\u00F3pia.gdsbx", "co\u0301pia (1).gdsbx", false)]
        [InlineData("c\u00F3pia.gdsbx", "copia.gdsbx", false)]
        public void NamesThatDifferOnlyInUnicodeForm_ProveNothing(string first, string second, bool? expected)
        {
            var one = $"/storage/emulated/0/Download/{first}";
            var other = $"/data/media/0/Download/{second}";

            Assert.Equal(expected, SharedStoragePath.AreSame(one, other));
            Assert.Equal(expected, SharedStoragePath.AreSame(other, one));
        }

        // Um provedor de nuvem pode entregar o mesmo documento por dois arquivos do próprio cache.
        [Theory]
        [InlineData("/storage/emulated/0/Android/data/com.nuvem/cache/1/cofre.gdsbx")]
        [InlineData("/storage/emulated/0/Android/media/com.nuvem/cofre.gdsbx")]
        [InlineData("/storage/emulated/10/Android/data/com.nuvem/cache/cofre.gdsbx")]
        [InlineData("/storage/emulated/0/Android/cofre.gdsbx")]
        [InlineData("/storage/emulated/0/ANDROID/data/com.nuvem/cache/cofre.gdsbx")]
        [InlineData("/mnt/user/0/emulated/0/Android/data/com.nuvem/cache/cofre.gdsbx")]
        [InlineData("/mnt/pass_through/0/emulated/0/Android/data/com.nuvem/cache/cofre.gdsbx")]
        [InlineData("/mnt/installer/0/emulated/0/Android/data/com.nuvem/cache/cofre.gdsbx")]
        [InlineData("/mnt/androidwritable/0/emulated/0/Android/data/com.nuvem/cache/cofre.gdsbx")]
        [InlineData("/data/media/0/android/data/com.nuvem/cache/cofre.gdsbx")]
        [InlineData("/storage/1234-ABCD/Android/data/com.nuvem/cache/cofre.gdsbx")]
        [InlineData("/mnt/user/0/1234-ABCD/Android/data/com.nuvem/cache/cofre.gdsbx")]
        [InlineData("/mnt/media_rw/1234-ABCD/android/data/com.nuvem/cache/cofre.gdsbx")]
        [InlineData("/storage/emulated/0/.transforms/synthetic/picker/0/cofre.gdsbx")]
        [InlineData("/mnt/user/0/emulated/0/.Transforms/synthetic/cofre.gdsbx")]
        [InlineData("/data/media/0/.transforms/synthetic/cofre.gdsbx")]
        [InlineData("/storage/1234-ABCD/.transforms/synthetic/cofre.gdsbx")]
        [InlineData("/mnt/media_rw/1234-ABCD/.TRANSFORMS/synthetic/cofre.gdsbx")]
        public void FilesKeptByAppsOrMadeUpByTheSystem_ProveNothing(string path)
        {
            const string Known = "/storage/emulated/0/Download/cofre.gdsbx";

            Assert.Null(SharedStoragePath.Normalize(path));
            Assert.Null(SharedStoragePath.AreSame(path, Known));
            Assert.Null(SharedStoragePath.AreSame(Known, path));
            Assert.Null(SharedStoragePath.AreSame(path, path));
            Assert.Null(SharedStoragePath.AreSame(path, path.Replace("cofre", "cofre-2", StringComparison.Ordinal)));
        }

        [Theory]
        [InlineData("/data/media/0/Download/Android/cofre.gdsbx", "/storage/emulated/0/Download/Android/cofre.gdsbx")]
        [InlineData("/mnt/media_rw/1234-ABCD/Cofres/Android/cofre.gdsbx", "/storage/1234-ABCD/Cofres/Android/cofre.gdsbx")]
        [InlineData("/data/media/0/Download/.transforms/cofre.gdsbx", "/storage/emulated/0/Download/.transforms/cofre.gdsbx")]
        [InlineData("/data/media/0/Android antigo/cofre.gdsbx", "/storage/emulated/0/Android antigo/cofre.gdsbx")]
        public void AFolderOfThePersonWithASimilarName_IsStillRecognized(string path, string expected)
        {
            Assert.Equal(expected, SharedStoragePath.Normalize(path));
            Assert.True(SharedStoragePath.AreSame(path, expected));
        }

        // Dois caches do mesmo documento da nuvem têm caminhos diferentes.
        [Theory]
        [InlineData("/data/media/0/Download/cofre.gdsbx", true, true)]
        [InlineData("/data/media/0/Download/cofre.gdsbx", false, true)]
        [InlineData("/data/media/0/Download/outro.gdsbx", true, false)]
        [InlineData("/data/media/0/Download/outro.gdsbx", false, null)]
        [InlineData("/data/user/0/com.nuvem/cache/cofre.gdsbx", true, null)]
        [InlineData("/data/user/0/com.nuvem/cache/cofre.gdsbx", false, null)]
        [InlineData(null, true, null)]
        public void DifferentPaths_OnlyProveDifferentFilesWhenBothAreLocal(string? path, bool areBothLocal, bool? expected)
        {
            const string Known = "/storage/emulated/0/Download/cofre.gdsbx";

            Assert.Equal(expected, SharedStoragePath.AreSame(path, Known, areBothLocal));
            Assert.Equal(expected, SharedStoragePath.AreSame(Known, path, areBothLocal));
        }

        // Montado aqui porque um atributo não guarda um par substituto quebrado.
        [Fact]
        public void InvalidUnicode_ProvesNothing()
        {
            var broken = $"/storage/emulated/0/cofre{(char)0xD800}.gdsbx";

            Assert.Null(SharedStoragePath.AreSame(broken, "/storage/emulated/0/cofre.gdsbx"));
            Assert.Null(SharedStoragePath.AreSame("/storage/emulated/0/cofre.gdsbx", broken));
            Assert.Null(SharedStoragePath.AreSame(broken, broken));
        }
    }
}
