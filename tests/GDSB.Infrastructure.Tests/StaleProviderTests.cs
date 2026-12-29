using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using System.Security.Cryptography;
using Xunit;
using static GDSB.Infrastructure.Tests.VaultHarness;

namespace GDSB.Infrastructure.Tests
{
    // Um provedor de nuvem que entrega a última versão baixada e só busca a nova depois de ser lido.
    public sealed class StaleProviderTests : IDisposable
    {
        private static readonly TimeSpan FullWait = TimeSpan.FromSeconds(3);

        private readonly VaultHarness _app = new();
        private readonly string _path;

        public StaleProviderTests() => _path = _app.PathOf();

        public void Dispose() => _app.Dispose();

        private static SaveOptions Expecting(string signature, SaveBackup backup = SaveBackup.Default) =>
            new() { ExpectedSignature = signature, Backup = backup };

        // Um cofre aberto aqui há tempo suficiente para a última gravação não valer mais como em dia.
        private ProfileOpenResult OpenInTheCloud()
        {
            _app.CreateVault(_path);
            _app.Advance(TimeSpan.FromMinutes(5));
            var opened = _app.Vaults.Open(_path, VaultUnlockCode);
            _app.Files.StalePlace = _path;
            _app.Files.Reads.Clear();
            return opened;
        }

        // Muda o arquivo por fora e faz as próximas leituras ainda entregarem a versão velha. A anotação
        // tem o tamanho da original: o tamanho informado não denuncia a troca.
        private (byte[] Old, byte[] New) OtherDeviceSaves(int staleReads, string path)
        {
            var old = File.ReadAllBytes(path);
            _app.Files.StalePlace = null;
            var other = _app.NewOtherDevice();
            var opened = other.Open(path, VaultUnlockCode);
            opened.Profile.Boxes[0].Obs = "de la";
            other.Save(path, opened.Profile, VaultUnlockCode, Expecting(opened.Signature));

            Serve(Enumerable.Repeat(old, staleReads).ToArray());
            _app.Files.StalePlace = path;
            _app.Files.Reads.Clear();
            return (old, File.ReadAllBytes(path));
        }

        private void Serve(params byte[][] contents)
        {
            foreach (var content in contents)
                _app.Files.NextReads.Enqueue(() => content);
        }

        private void AssertNothingWritten(int writesBefore, byte[] onDisk, string path)
        {
            Assert.Equal(writesBefore, _app.Files.Writes);
            Assert.Equal(onDisk, File.ReadAllBytes(path));
            Assert.Empty(_app.BackupsOf(path));
        }

        [Theory]
        [InlineData(SaveBackup.Default)]
        [InlineData(SaveBackup.Keep)]
        [InlineData(SaveBackup.Transient)]
        public void WhenTheNewVersionShowsUpWhileRereading_TheSaveIsRefusedAndTheirsStays(SaveBackup backup)
        {
            var here = OpenInTheCloud();
            var (_, theirs) = OtherDeviceSaves(staleReads: 6, _path);
            var writes = _app.Files.Writes;
            here.Profile.Boxes[1].Pass = "daqui";

            Assert.Throws<VaultChangedOutsideException>(
                () => _app.Vaults.Save(_path, here.Profile, VaultUnlockCode, Expecting(here.Signature, backup)));

            AssertNothingWritten(writes, theirs, _path);
            Assert.Equal(TimeSpan.FromMilliseconds(1800), _app.Waited);
        }

        [Fact]
        public void WhenTheFirstReadAlreadyShowsTheChange_ItIsRefusedWithoutWaiting()
        {
            var here = OpenInTheCloud();
            OtherDeviceSaves(staleReads: 0, _path);

            Assert.Throws<VaultChangedOutsideException>(
                () => _app.Vaults.Save(_path, here.Profile, VaultUnlockCode, Expecting(here.Signature)));

            Assert.Equal(TimeSpan.Zero, _app.Waited);
        }

        [Fact]
        public void WhenNothingChanged_ItWaitsOnceAndSavesInARowDoNotWaitAgain()
        {
            var here = OpenInTheCloud();

            here.Profile.Boxes[0].Obs = "um";
            var signature = _app.Vaults.Save(_path, here.Profile, VaultUnlockCode, Expecting(here.Signature));
            Assert.Equal(FullWait, _app.Waited);
            Assert.Equal(["antes"], _app.NotesBackedUpFor(_path));

            here.Profile.Boxes[0].Obs = "dois";
            _app.Advance(TimeSpan.FromSeconds(9));
            signature = _app.Vaults.Save(_path, here.Profile, VaultUnlockCode, Expecting(signature));
            Assert.Equal(FullWait, _app.Waited);

            here.Profile.Boxes[0].Obs = "três";
            _app.Advance(TimeSpan.FromSeconds(10));
            _app.Vaults.Save(_path, here.Profile, VaultUnlockCode, Expecting(signature));
            Assert.Equal(FullWait * 2, _app.Waited);
            Assert.Equal("três", _app.NoteIn(_path));
        }

        private static readonly string[] UncheckedNames = ["Default", "Keep", "Transient", "NewFile", "RestoreOverItself"];

        public static TheoryData<string> UncheckedSaves => new(UncheckedNames);

        private static SaveOptions OptionsOf(string name) => name switch
        {
            "Keep" => SaveOptions.Keep,
            "Transient" => SaveOptions.Transient,
            "NewFile" => SaveOptions.NewFile,
            "RestoreOverItself" => SaveOptions.RestoreOverItself,
            _ => SaveOptions.Default,
        };

        [Theory]
        [MemberData(nameof(UncheckedSaves))]
        public void SavingWithoutASignature_BacksUpTheNewVersion(string options)
        {
            var here = OpenInTheCloud();
            var (_, theirs) = OtherDeviceSaves(staleReads: 6, _path);
            here.Profile.Boxes[0].Obs = "daqui";

            _app.Vaults.Save(_path, here.Profile, VaultUnlockCode, OptionsOf(options));

            Assert.Contains(_app.BackupsOf(_path), backup => _app.Store.Read(backup).AsSpan().SequenceEqual(theirs));
            Assert.Equal("daqui", _app.NoteIn(_path));
        }

        [Fact]
        public void CopyingOverAnExistingFile_BacksUpTheNewVersion()
        {
            var source = _app.PathOf("origem.gdsbx");
            _app.CreateVault(source, Sample("origem"));
            _app.CreateVault(_path);
            _app.Advance(TimeSpan.FromMinutes(5));
            var (_, theirs) = OtherDeviceSaves(staleReads: 6, _path);

            var result = _app.Copy(source, _path);

            Assert.Equal(VaultCopyStatus.Copied, result.Status);
            Assert.Equal("origem", _app.NoteIn(_path));
            Assert.Equal(theirs, _app.Store.Read(Assert.Single(_app.BackupsOf(_path))));
        }

        // Cada leitura que o provedor pode estragar: a segunda, no meio da espera, e a última.
        [Theory]
        [InlineData(1, false)]
        [InlineData(1, true)]
        [InlineData(10, false)]
        [InlineData(10, true)]
        public void WhenARereadFailsOrComesEmpty_NothingIsWritten(int goodReads, bool comesEmpty)
        {
            foreach (var options in UncheckedNames.Select(OptionsOf))
            {
                using var app = new VaultHarness();
                var path = app.PathOf();
                var profile = app.CreateVault(path);
                app.Advance(TimeSpan.FromMinutes(5));
                var onDisk = File.ReadAllBytes(path);
                app.Files.HidesSizes = true;
                app.Files.StalePlace = path;
                Break(app, onDisk, goodReads, comesEmpty);
                var writes = app.Files.Writes;

                Assert.Throws<IOException>(() => app.Vaults.Save(path, profile, VaultUnlockCode, options));

                Assert.Equal(writes, app.Files.Writes);
                Assert.Equal(onDisk, File.ReadAllBytes(path));
                Assert.Empty(app.BackupsOf(path));
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void WhenARereadOfTheCopyDestinationFailsOrComesEmpty_NothingIsWritten(bool comesEmpty)
        {
            var source = _app.PathOf("origem.gdsbx");
            _app.CreateVault(source, Sample("origem"));
            _app.CreateVault(_path);
            _app.Advance(TimeSpan.FromMinutes(5));
            var onDisk = File.ReadAllBytes(_path);
            _app.Files.HidesSizes = true;
            _app.Files.StalePlace = _path;
            Break(_app, onDisk, goodReads: 3, comesEmpty);
            var writes = _app.Files.Writes;

            Assert.Equal(VaultCopyStatus.DestinationUnreadable, _app.Copy(source, _path).Status);

            AssertNothingWritten(writes, onDisk, _path);
        }

        private static void Break(VaultHarness app, byte[] content, int goodReads, bool comesEmpty)
        {
            for (var i = 0; i < goodReads; i++)
                app.Files.NextReads.Enqueue(() => content);

            app.Files.NextReads.Enqueue(() => comesEmpty ? [] : throw new IOException("nuvem fora do ar"));
        }

        // A espera viu a versão nova, mas a leitura que vale, logo antes de gravar, não a trouxe.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void WhenTheProviderTakesTheNewVersionBack_NothingIsWritten(bool comesEmpty)
        {
            var here = OpenInTheCloud();
            var (old, theirs) = OtherDeviceSaves(staleReads: 1, _path);
            _app.Files.HidesSizes = true;
            Serve(theirs, comesEmpty ? [] : old);
            var writes = _app.Files.Writes;

            Assert.Throws<IOException>(
                () => _app.Vaults.Save(_path, here.Profile, VaultUnlockCode, SaveOptions.RestoreOverItself));

            AssertNothingWritten(writes, theirs, _path);
        }

        [Fact]
        public void AnEmptyFileTheSaveDialogJustCreated_IsNotWaitedFor()
        {
            File.WriteAllBytes(_path, []);
            _app.Files.StalePlace = _path;

            _app.CreateVault(_path);

            Assert.Equal(TimeSpan.Zero, _app.Waited);
            Assert.Equal("antes", _app.NoteIn(_path));
        }

        // O resto de uma gravação daqui não prova que o outro aparelho não gravou depois.
        [Fact]
        public void AfterASaveThatStoppedHalfway_TheirNewVersionIsStillWaitedFor()
        {
            var here = OpenInTheCloud();
            _app.Files.FailWritesAfterBytes = 20;
            _app.Files.FailingWrites = 1;
            Assert.Throws<IOException>(
                () => _app.Vaults.Save(_path, here.Profile, VaultUnlockCode, Expecting(here.Signature)));
            _app.Advance(TimeSpan.FromMinutes(1));

            var leftover = File.ReadAllBytes(_path);
            var theirs = File.ReadAllBytes(Assert.Single(_app.BackupsOf(_path)).Id);
            theirs[^1] ^= 0xFF;
            File.WriteAllBytes(_path, theirs);
            Serve(leftover, leftover, leftover);

            Assert.Throws<VaultChangedOutsideException>(
                () => _app.Vaults.Save(_path, here.Profile, VaultUnlockCode, Expecting(here.Signature)));
            Assert.Equal(theirs, File.ReadAllBytes(_path));
        }

        [Fact]
        public void InAnOrdinaryPlace_NothingIsReadTwiceAndNobodyWaits()
        {
            var here = OpenInTheCloud();
            _app.Files.StalePlace = null;

            _app.Vaults.Save(_path, here.Profile, VaultUnlockCode, Expecting(here.Signature));
            Assert.Equal([_path], _app.Files.Reads);

            _app.Files.Reads.Clear();
            _app.Vaults.ReadLatestSignature(_path, _app.Vaults.ReadSignature(_path));
            Assert.Equal([_path, _path], _app.Files.Reads);

            // Uma leitura para guardar o que havia, outra para conferir a cópia.
            var source = _app.PathOf("origem.gdsbx");
            _app.CreateVault(source, Sample("origem"));
            _app.Files.Reads.Clear();
            Assert.Equal(VaultCopyStatus.Copied, _app.Copy(source, _path).Status);
            Assert.Equal(2, _app.Files.Reads.Count(read => read == _path));
            Assert.Equal(TimeSpan.Zero, _app.Waited);
        }

        [Fact]
        public void ReadLatestSignature_AnswersAsSoonAsTheNewVersionShowsUp()
        {
            var here = OpenInTheCloud();
            var (_, theirs) = OtherDeviceSaves(staleReads: 4, _path);

            Assert.Equal(Convert.ToHexString(SHA256.HashData(theirs)), _app.Vaults.ReadLatestSignature(_path, here.Signature));

            Assert.Equal(TimeSpan.FromMilliseconds(1200), _app.Waited);
        }

        [Fact]
        public void ReadLatestSignature_WithoutAChange_AnswersTheKnownOneAfterTheWait()
        {
            var here = OpenInTheCloud();

            Assert.Equal(here.Signature, _app.Vaults.ReadLatestSignature(_path, here.Signature));
            Assert.Equal(FullWait, _app.Waited);

            // A gravação logo em seguida aproveita essa espera.
            _app.Vaults.Save(_path, here.Profile, VaultUnlockCode, Expecting(here.Signature));
            Assert.Equal(FullWait, _app.Waited);
        }

        // O bloqueio do cofre guarda uma versão e não pode ficar esperando a nuvem.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void WhileWaiting_AnotherThreadCanKeepAVersion(bool isSaving)
        {
            var here = OpenInTheCloud();
            var kept = false;
            _app.DuringWait = () =>
            {
                _app.DuringWait = null;
                var other = new Thread(
                    () => _app.Vaults.KeepVersion(_path, here.Profile, VaultUnlockCode, here.Signature))
                { IsBackground = true };
                other.Start();
                kept = other.Join(TimeSpan.FromSeconds(20));
            };

            if (isSaving)
                _app.Vaults.Save(_path, here.Profile, VaultUnlockCode, Expecting(here.Signature));
            else
                _app.Vaults.ReadLatestSignature(_path, here.Signature);

            Assert.True(kept);
        }

        // O relógio monotônico para com o aparelho dormindo; o de parede pode andar para trás.
        [Theory]
        [InlineData(0, 3600, true)]
        [InlineData(3600, 0, true)]
        [InlineData(1, -60, true)]
        [InlineData(9, 9, false)]
        public void HowLongAPlaceStaysCurrent_NeedsBothClocksToAgree(int monotonicSeconds, int wallSeconds, bool mayBeBehind)
        {
            var clock = new TwoClocks();
            _app.Files.StalePlace = _path;
            var latest = new LatestContentReader(_app.Files, clock);
            Assert.True(latest.MayBeBehind(_path));
            latest.MarkCurrent(_path);
            Assert.False(latest.MayBeBehind(_path));

            clock.Monotonic += TimeSpan.FromSeconds(monotonicSeconds);
            clock.Wall += TimeSpan.FromSeconds(wallSeconds);

            Assert.Equal(mayBeBehind, latest.MayBeBehind(_path));
        }

        private sealed class TwoClocks : TimeProvider
        {
            public TimeSpan Monotonic { get; set; } = TimeSpan.FromHours(1);

            public DateTimeOffset Wall { get; set; } = new(2026, 9, 2, 8, 0, 0, TimeSpan.Zero);

            public override long TimestampFrequency => TimeSpan.TicksPerSecond;

            public override long GetTimestamp() => Monotonic.Ticks;

            public override DateTimeOffset GetUtcNow() => Wall;
        }
    }
}
