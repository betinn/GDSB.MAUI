using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using Xunit;
using static GDSB.Infrastructure.Tests.VaultHarness;

namespace GDSB.Infrastructure.Tests
{
    // A espera pela versão nova, adiantada em segundo plano enquanto o cofre está aberto.
    public sealed class KeepCurrentTests : IDisposable
    {
        private static readonly TimeSpan FullWait = TimeSpan.FromSeconds(3);

        // A primeira leitura e uma a cada 300 ms até o fim da espera.
        private const int ReadsInAFullSaveWait = 11;

        // Teto para que um defeito vire falha, e não um teste que não termina.
        private static readonly TimeSpan Ceiling = TimeSpan.FromSeconds(20);

        private readonly VaultHarness _app = new();
        private readonly string _path;

        public KeepCurrentTests() => _path = _app.PathOf();

        public void Dispose() => _app.Dispose();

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

        // Muda o arquivo por fora e faz as próximas leituras ainda entregarem a versão velha.
        private (byte[] Old, byte[] New) OtherDeviceSaves(int staleReads)
        {
            var old = File.ReadAllBytes(_path);
            _app.Files.StalePlace = null;
            var other = _app.NewOtherDevice();
            var opened = other.Open(_path, VaultUnlockCode);
            opened.Profile.Boxes[0].Obs = "de la";
            other.Save(_path, opened.Profile, VaultUnlockCode, new() { ExpectedSignature = opened.Signature });

            Serve(old, staleReads);
            _app.Files.StalePlace = _path;
            _app.Files.Reads.Clear();
            return (old, File.ReadAllBytes(_path));
        }

        private void Serve(byte[] content, int times)
        {
            for (var i = 0; i < times; i++)
                _app.Files.NextReads.Enqueue(() => content);
        }

        private void KeepCurrent(ProfileOpenResult here) => _app.Vaults.KeepCurrent(_path, here.Signature);

        private string Save(ProfileOpenResult here, string? signature = null) =>
            _app.Vaults.Save(
                _path, here.Profile, VaultUnlockCode, new() { ExpectedSignature = signature ?? here.Signature });

        private void AssertRefusedAndTheirsStays(ProfileOpenResult here, byte[] theirs)
        {
            var writes = _app.Files.Writes;

            Assert.Throws<VaultChangedOutsideException>(() => Save(here));

            Assert.Equal(writes, _app.Files.Writes);
            Assert.Equal(theirs, File.ReadAllBytes(_path));
            Assert.Empty(_app.BackupsOf(_path));
        }

        [Fact]
        public void WithTheKnownFile_TheNextSaveDoesNotWaitAndStillBacksUp()
        {
            var here = OpenInTheCloud();
            KeepCurrent(here);
            Assert.Equal(FullWait, _app.Waited);
            here.Profile.Boxes[0].Obs = "daqui";

            Save(here);

            Assert.Equal(FullWait, _app.Waited);
            Assert.Equal("daqui", _app.NoteIn(_path));
            Assert.Equal(["antes"], _app.NotesBackedUpFor(_path));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(2)]
        public void WhenItSeesAChangeFromAnotherDevice_TheNextSaveIsRefused(int staleReads)
        {
            var here = OpenInTheCloud();
            var (_, theirs) = OtherDeviceSaves(staleReads);

            KeepCurrent(here);

            Assert.Empty(_app.Files.NextReads);
            AssertRefusedAndTheirsStays(here, theirs);
        }

        [Fact]
        public void WhenTheProviderTakesBackTheVersionItSaw_TheNextSaveWaitsInFull()
        {
            var here = OpenInTheCloud();
            KeepCurrent(here);
            _app.Advance(TimeSpan.FromSeconds(3));
            var (old, theirs) = OtherDeviceSaves(staleReads: 1);
            KeepCurrent(here);
            Serve(old, ReadsInAFullSaveWait);
            var before = _app.Waited;

            AssertRefusedAndTheirsStays(here, theirs);

            Assert.Equal(before + FullWait, _app.Waited);
        }

        [Theory]
        [InlineData(0, false)]
        [InlineData(0, true)]
        [InlineData(3, false)]
        [InlineData(3, true)]
        public void WhenAReadFailsOrComesEmpty_ItDoesNotThrowAndTheNextSaveWaitsInFull(int goodReads, bool comesEmpty)
        {
            var here = OpenInTheCloud();
            KeepCurrent(here);
            _app.Advance(TimeSpan.FromSeconds(3));
            Serve(File.ReadAllBytes(_path), goodReads);
            _app.Files.NextReads.Enqueue(
                () => comesEmpty ? [] : throw new UnauthorizedAccessException("sem acesso ao documento"));

            KeepCurrent(here);

            Assert.Empty(_app.Files.NextReads);
            var before = _app.Waited;
            Save(here);
            Assert.Equal(before + FullWait, _app.Waited);
        }

        [Fact]
        public void ASaveOfTheAppInTheMiddle_KeepsItsOwnMark()
        {
            var here = OpenInTheCloud();
            KeepCurrent(here);
            _app.Advance(TimeSpan.FromSeconds(3));
            string? saved = null;
            _app.DuringWait = () =>
            {
                _app.DuringWait = null;
                here.Profile.Boxes[0].Obs = "um";
                saved = Save(here);
            };
            KeepCurrent(here);
            Assert.NotNull(saved);
            var before = _app.Waited;

            here.Profile.Boxes[0].Obs = "dois";
            Save(here, saved);

            Assert.Equal(before, _app.Waited);
            Assert.Equal("dois", _app.NoteIn(_path));
        }

        [Fact]
        public void ASaveInTheMiddleOfARenewal_DoesNotWait()
        {
            var here = OpenInTheCloud();
            KeepCurrent(here);
            _app.Advance(TimeSpan.FromSeconds(3));
            TimeSpan? waitedBySave = null;
            _app.DuringWait = () =>
            {
                _app.DuringWait = null;
                var before = _app.Waited;
                here.Profile.Boxes[0].Obs = "daqui";
                Save(here);
                waitedBySave = _app.Waited - before;
            };

            KeepCurrent(here);

            Assert.Equal(TimeSpan.Zero, waitedBySave);
            Assert.Equal("daqui", _app.NoteIn(_path));
        }

        [Fact]
        public void InAnOrdinaryPlace_NothingIsRead()
        {
            var here = OpenInTheCloud();
            _app.Files.StalePlace = null;

            KeepCurrent(here);

            Assert.Empty(_app.Files.Reads);
            Assert.Equal(TimeSpan.Zero, _app.Waited);
        }

        [Theory]
        [InlineData(1999, false)]
        [InlineData(2000, true)]
        public void CalledAgain_ItOnlyReadsAfterTwoSeconds(int milliseconds, bool reads)
        {
            var here = OpenInTheCloud();
            KeepCurrent(here);
            _app.Advance(TimeSpan.FromMilliseconds(milliseconds));
            _app.Files.Reads.Clear();

            KeepCurrent(here);

            Assert.Equal(reads, _app.Files.Reads.Count > 0);
        }

        [Theory]
        [InlineData(9999, false)]
        [InlineData(10000, true)]
        public void ItsMarkExpiresAfterTenSeconds(int milliseconds, bool waitsAgain)
        {
            var here = OpenInTheCloud();
            KeepCurrent(here);
            _app.Advance(TimeSpan.FromMilliseconds(milliseconds));
            var before = _app.Waited;

            Save(here);

            Assert.Equal(waitsAgain ? before + FullWait : before, _app.Waited);
        }

        // Velha, velha, nova, velha: recusar uma vez não pode deixar a segunda tentativa passar por cima.
        [Fact]
        public void AfterARefusedSave_TheNextOneStillWaitsAndDoesNotOverwrite()
        {
            var here = OpenInTheCloud();
            var (old, theirs) = OtherDeviceSaves(staleReads: 2);
            Assert.Throws<VaultChangedOutsideException>(() => Save(here));
            Serve(old, 3);
            var before = _app.Waited;

            AssertRefusedAndTheirsStays(here, theirs);

            Assert.Equal(before + TimeSpan.FromMilliseconds(900), _app.Waited);
        }

        [Fact]
        public void WhenTheSaveFindsTheChangeDespiteAValidMark_TheNextOneDoesNotOverwrite()
        {
            var here = OpenInTheCloud();
            KeepCurrent(here);
            var (old, theirs) = OtherDeviceSaves(staleReads: 0);
            Assert.Throws<VaultChangedOutsideException>(() => Save(here));
            Serve(old, 3);

            AssertRefusedAndTheirsStays(here, theirs);
        }

        [Fact]
        public void WhenReadLatestSignatureSeesTheChange_TheNextSaveDoesNotOverwrite()
        {
            var here = OpenInTheCloud();
            var (old, theirs) = OtherDeviceSaves(staleReads: 1);
            Assert.NotEqual(here.Signature, _app.Vaults.ReadLatestSignature(_path, here.Signature));
            Serve(old, 3);

            AssertRefusedAndTheirsStays(here, theirs);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MarkingBehindDuringARefresh_WinsOverIt(bool hadMark)
        {
            _app.Files.StalePlace = _path;
            var clock = new ManualClock();
            var markedMidway = false;
            LatestContentReader? latest = null;
            latest = new LatestContentReader(_app.Files, clock, elapsed =>
            {
                clock.Elapsed += elapsed;
                latest!.MarkBehind(_path);
                markedMidway = true;
            });
            if (hadMark)
            {
                latest.MarkCurrent(_path);
                clock.Elapsed += TimeSpan.FromSeconds(3);
            }

            latest.Refresh(_path, () => new byte[] { 1 }, _ => true);

            Assert.True(markedMidway);
            Assert.True(latest.MayBeBehind(_path));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ItNeverWritesNorBacksUp(bool changedElsewhere)
        {
            var here = OpenInTheCloud();
            if (changedElsewhere)
                OtherDeviceSaves(staleReads: 2);
            var onDisk = File.ReadAllBytes(_path);
            var writes = _app.Files.Writes;

            KeepCurrent(here);

            Assert.Equal(writes, _app.Files.Writes);
            Assert.Equal(onDisk, File.ReadAllBytes(_path));
            Assert.Empty(_app.Store.List());
        }

        [Fact]
        public void ASaveJoinsARenewalRunningOnAnotherThread()
        {
            var here = OpenInTheCloud();
            using var renewing = new ManualResetEventSlim();
            using var saveArrived = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            _app.DuringWait = () =>
            {
                _app.DuringWait = null;
                renewing.Set();
                release.Wait(Ceiling);
            };

            // Threads próprias: com a suíte inteira rodando, a fila do Task.Run demora mais que o teto.
            var renewal = new Thread(() => KeepCurrent(here)) { IsBackground = true };
            var save = new Thread(() => Save(here)) { IsBackground = true };
            renewal.Start();

            try
            {
                Assert.True(renewing.Wait(Ceiling));
                _app.Files.DuringStaleCheck = saveArrived.Set;
                save.Start();
                Assert.True(saveArrived.Wait(Ceiling));

                // Prazo para provar que ela não termina: presa à renovação, não há como terminar antes.
                Assert.False(save.Join(TimeSpan.FromMilliseconds(300)));

                release.Set();
                Assert.True(renewal.Join(Ceiling));
                Assert.True(save.Join(Ceiling));
            }
            finally
            {
                release.Set();
                _app.Files.DuringStaleCheck = null;
            }

            Assert.Equal(FullWait, _app.Waited);
            Assert.Equal(2, _app.Files.Writes);
        }

        private sealed class ManualClock : TimeProvider
        {
            public TimeSpan Elapsed { get; set; } = TimeSpan.FromHours(1);

            public override long TimestampFrequency => TimeSpan.TicksPerSecond;

            public override long GetTimestamp() => Elapsed.Ticks;

            public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 9, 2, 8, 0, 0, TimeSpan.Zero) + Elapsed;
        }
    }
}
