using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.Domain.Interfaces;
using GDSB.Domain.Merge;
using GDSB.Domain.Trash;
using System.Security.Cryptography;
using System.Text.Json;

namespace GDSB.MAUI.Services
{
    /// <summary>
    /// O que se leu do arquivo. KeptMine diz que o que este aparelho tinha não está inteiro nele e foi
    /// para os backups.
    /// </summary>
    public sealed record OutsideVersion(Profile Profile, string Signature, bool KeptMine)
    {
        // De que estado da memória a leitura partiu. Ver OpenVault.TryAdopt.
        internal int Revision { get; init; }

        internal string ReloadedToastKey => KeptMine ? "Conflict_ReloadedKeptToast" : "Conflict_ReloadedToast";

        // O Profile carrega senhas: o record não pode imprimi-lo.
        public override string ToString() => nameof(OutsideVersion);
    }

    /// <summary>O que o perfil tinha antes de receber o conteúdo do arquivo.</summary>
    public sealed class VaultReloadedEventArgs(string previousName, VaultSettings previousSettings) : EventArgs
    {
        public string PreviousName { get; } = previousName;

        public VaultSettings PreviousSettings { get; } = previousSettings;
    }

    /// <summary>
    /// Uma alteração em andamento no perfil compartilhado. Ver OpenVault.BeginChange.
    /// </summary>
    public sealed class VaultEdit : IDisposable
    {
        private readonly OpenVault _vault;

        internal VaultEdit(OpenVault vault) => _vault = vault;

        public void Dispose() => _vault.End(this);
    }

    /// <summary>
    /// O cofre aberto: onde ele está, a senha que vale agora e o que se sabe do arquivo (assinatura
    /// e itens como foram lidos ou gravados por último). A mesma instância passa de tela em tela
    /// pela navegação, para uma senha trocada ou uma gravação numa não continuar antiga na outra.
    /// A senha não se lê de fora: só chega a quem vai ler ou gravar, na hora.
    /// </summary>
    public sealed class OpenVault
    {
        /// <summary>Nome do parâmetro de navegação que leva esta instância.</summary>
        public const string NavigationKey = "Vault";

        // Dois arquivos vazios são iguais sem serem o mesmo.
        private static readonly string EmptyFileSignature = Convert.ToHexString(SHA256.HashData([]));

        // Por quanto tempo um backup próprio dispensa o seguinte. Sem isso, apagar itens um a um encheria
        // a retenção e expulsaria os backups dos outros dias.
        private static readonly TimeSpan OwnBackupWindow = TimeSpan.FromHours(1);

        // Por quanto tempo depois do último uso a conferência continua, e a pausa entre uma e outra.
        private static readonly TimeSpan InUseWindow = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan KeepCurrentInterval = TimeSpan.FromSeconds(1);

        // Uma leitura ou gravação do arquivo por vez: assim nenhuma leitura vê uma gravação daqui pela
        // metade. Pode ficar preso pelo tempo de uma leitura da nuvem, e por isso só se pega em
        // segundo plano, sempre antes de _state.
        private readonly Lock _file = new();

        // Um backup por versão. À parte de _file: o bloqueio guarda a versão sem esperar uma leitura da
        // nuvem que não termina. Sempre depois de _file e antes de _state.
        private readonly Lock _keeping = new();

        // O que está em memória. Preso só por instantes: é o único que a thread da tela pega.
        private readonly Lock _state = new();

        private readonly TimeProvider _clock;
        private readonly HashSet<VaultEdit> _edits = [];

        // As versões que Write guardou em backup próprio na última hora. Só se mexe aqui com _file preso.
        private readonly List<(DateTimeOffset At, IReadOnlyList<SecretBox> Boxes)> _ownBackups = [];

        private string _secret;
        private KnownContent _known;

        // Muda a cada alteração começada ou terminada e a cada conteúdo novo.
        private int _revision;
        private bool _isFrozen;

        // O último uso do cofre; null quando ele não está em uso.
        private DateTimeOffset? _lastUse;
        private bool _isKeepingCurrent;

        // A base que já foi para os backups, pela assinatura dela.
        private string? _keptSignature;

        // A conferência em andamento. Só a thread da tela mexe aqui.
        private Task<OutsideVersion?> _check = Task.FromResult<OutsideVersion?>(null);

        public OpenVault(string location, string secret, string signature, TimeProvider? clock = null)
        {
            Location = location;
            _secret = secret;
            _clock = clock ?? TimeProvider.System;
            _known = new KnownContent(signature, _clock.GetUtcNow());
        }

        public string Location { get; }

        /// <summary>Assinatura do conteúdo em que o perfil em memória se baseia.</summary>
        public string Signature => Known.Signature;

        /// <summary>Quando esse conteúdo foi lido ou gravado.</summary>
        public DateTimeOffset SyncedAtUtc => Known.SyncedAtUtc;

        public IReadOnlyList<BaseEntry> Baseline => Known.Boxes ?? [];

        /// <summary>O que este aparelho tinha por último já está nos backups.</summary>
        public bool IsBaselineKept => IsKept(Known);

        private KnownContent Known
        {
            get
            {
                lock (_state)
                    return _known;
            }
        }

        /// <summary>O perfil em memória passou a ser o que veio do arquivo. Ver TryAdopt.</summary>
        public event EventHandler<VaultReloadedEventArgs>? Reloaded;

        /// <summary>Guarda os itens como chegaram; depois disso quem atualiza é a própria instância.</summary>
        public void TrackBaseline(Profile profile)
        {
            lock (_state)
            {
                if (_known.Boxes is null)
                    _known = KnownContent.Of(profile).At(_known.Signature, _known.SyncedAtUtc);
            }
        }

        /// <summary>
        /// Chamado na thread da tela ANTES de alterar o perfil, e solto quando a gravação terminou ou a
        /// alteração foi desfeita. Até lá nenhuma leitura do arquivo, de nenhuma tela, troca o conteúdo
        /// do perfil, e as que já tinham começado são descartadas: sem isso a alteração sumiria e o
        /// que se gravaria, com sucesso, seria o conteúdo de fora.
        /// </summary>
        public VaultEdit BeginChange()
        {
            var edit = new VaultEdit(this);
            lock (_state)
            {
                _edits.Add(edit);
                _revision++;
            }

            return edit;
        }

        internal void End(VaultEdit edit)
        {
            lock (_state)
            {
                if (_edits.Remove(edit))
                    _revision++;
            }
        }

        /// <summary>O bloqueio começou: o conteúdo não é mais trocado.</summary>
        public void Freeze()
        {
            lock (_state)
                _isFrozen = true;
        }

        /// <summary>
        /// A pessoa está usando o cofre: mantém em dia, em segundo plano, a conferência do arquivo que a
        /// próxima gravação faria com ela esperando. Volta na hora e não lança; pode ser chamado a cada
        /// toque. Para sozinho algum tempo depois do último uso. Ver IProfileFileService.KeepCurrent.
        /// </summary>
        public void KeepCurrentWhileInUse(IProfileFileService files)
        {
            lock (_state)
            {
                if (_isFrozen)
                    return;

                _lastUse = _clock.GetUtcNow();
                if (_isKeepingCurrent)
                    return;

                _isKeepingCurrent = true;
            }

            _ = Task.Run(() => KeepCurrentAsync(files));
        }

        /// <summary>A pessoa saiu do cofre: nenhuma conferência nova começa até o próximo uso.</summary>
        public void StopKeepingCurrent()
        {
            lock (_state)
                _lastUse = null;
        }

        // Não pega _file nem _keeping: nem uma gravação nem o bloqueio podem esperar por ela.
        private async Task KeepCurrentAsync(IProfileFileService files)
        {
            try
            {
                while (ContinuesKeepingCurrent())
                {
                    files.KeepCurrent(Location, Signature);
                    await Task.Delay(KeepCurrentInterval, _clock);
                }
            }
            catch (Exception)
            {
                // É só um adiantamento: Save confere por conta própria, e o próximo uso recomeça.
                lock (_state)
                    _isKeepingCurrent = false;
            }
        }

        // Decidir parar e deixar de constar como em andamento é um passo só: um uso que chegue logo
        // depois começa outra. Um uso à frente de agora é relógio que andou para trás: para.
        private bool ContinuesKeepingCurrent()
        {
            lock (_state)
            {
                var idle = _clock.GetUtcNow() - _lastUse;
                _isKeepingCurrent = !_isFrozen && idle >= TimeSpan.Zero && idle < InUseWindow;
                return _isKeepingCurrent;
            }
        }

        /// <summary>
        /// Grava no próprio cofre. "save" recebe a senha e as opções já com a assinatura esperada e
        /// devolve a do que gravou. Uma gravação por vez no mesmo cofre. Quando a Lixeira nasce no
        /// arquivo ou algo sai dela de vez, a versão anterior ganha um backup que as gravações seguintes
        /// não substituem (a retenção ainda o apaga), se nenhum da última hora já serve.
        /// </summary>
        public void Write(Profile profile, SaveBackup backup, Func<string, SaveOptions, string> save)
        {
            lock (_file)
            {
                // Antes de gravar: a base nunca pode ter algo que não foi para o arquivo.
                var content = KnownContent.Of(profile);
                var now = _clock.GetUtcNow();
                var before = Baseline.Select(entry => entry.Snapshot).ToList();
                var needsOwn = VaultTrash.NeedsOwnBackup(before, profile.Boxes, RecentOwnBackups(now));

                Commit(content, save(_secret, Expecting(needsOwn ? SaveBackup.Keep : backup, Signature)));
                if (needsOwn)
                    _ownBackups.Add((now, before));
            }
        }

        /// <summary>Grava com a senha nova e só passa a valer se a gravação não lançar.</summary>
        public void Rekey(string newSecret, Profile profile, Func<string, SaveOptions, string> save)
        {
            lock (_file)
            {
                var content = KnownContent.Of(profile);

                // A última versão que abre com a senha antiga não sai pela rajada.
                var signature = save(newSecret, Expecting(SaveBackup.Keep, Signature));
                _secret = newSecret;
                Commit(content, signature);

                // Só abrem com a senha antiga, e quem a troca pode mandar apagá-los.
                _ownBackups.Clear();
            }
        }

        /// <summary>
        /// Grava por cima do conteúdo que se acabou de ler (o de outro aparelho, já juntado),
        /// sempre com backup próprio. Nada muda aqui: quem chamou entrega o resultado a TryAdopt.
        /// </summary>
        public string WriteOver(string readSignature, Func<string, SaveOptions, string> save)
        {
            lock (_file)
                return save(_secret, Expecting(SaveBackup.Keep, readSignature));
        }

        /// <summary>Empresta a senha para o que não grava neste cofre (copiar, outro arquivo).</summary>
        public void Use(Action<string> action)
        {
            lock (_file)
                action(_secret);
        }

        /// <summary>
        /// Lê o arquivo de novo com a senha atual. Nada muda na tela: ver TryAdopt. Se o que este
        /// aparelho tinha por último não está inteiro no que se leu, vai antes para os backups; não
        /// dando para guardar, a leitura lança.
        /// </summary>
        public OutsideVersion Reopen(IProfileFileService files)
        {
            lock (_file)
                return Read(files);
        }

        /// <summary>
        /// O que outro pôs no arquivo, ou null quando ele segue como este app o conhece ou tem só o
        /// resto de uma gravação daqui que deu erro. No mais, como Reopen.
        /// </summary>
        public OutsideVersion? ReadOutsideChange(IProfileFileService files)
        {
            lock (_file)
            {
                if (files.ReadLatestSignature(Location, Signature) == Signature
                    || files.InspectOwnWrite(Location) != OwnWriteState.None)
                    return null;

                return Read(files);
            }
        }

        /// <summary>
        /// A conferência ao voltar para o app: recarrega um arquivo mudado por fora e devolve o que
        /// passou a valer, ou null se nada mudou ou se há uma alteração em andamento. Uma só por
        /// cofre: a tela que chega no meio recebe o resultado da que já começou. Lança se o arquivo
        /// não abrir ou não se deixar ler.
        /// </summary>
        public Task<OutsideVersion?> CheckAsync(Profile profile, IProfileFileService files)
        {
            if (_check.IsCompleted)
                _check = CheckNowAsync(profile, files);

            return _check;
        }

        private async Task<OutsideVersion?> CheckNowAsync(Profile profile, IProfileFileService files)
        {
            lock (_state)
            {
                if (_isFrozen || _edits.Count > 0)
                    return null;
            }

            var read = await Task.Run(() => ReadOutsideChange(files));
            return read is not null && TryAdopt(profile, read) ? read : null;
        }

        /// <summary>
        /// Recarrega depois de uma gravação recusada. Null quando o conteúdo não pôde ser trocado
        /// (ver TryAdopt); lança como Reopen.
        /// </summary>
        public async Task<OutsideVersion?> ReloadAsync(Profile profile, IProfileFileService files, VaultEdit? own = null)
        {
            var read = await Task.Run(() => Reopen(files));
            return TryAdopt(profile, read, own) ? read : null;
        }

        /// <summary>
        /// Guarda nos backups o que este aparelho tinha por último, se ainda não guardou, para quando a
        /// memória pode ser o único lugar onde isso está. Não espera uma leitura em andamento. Lança se não
        /// conseguir.
        /// </summary>
        public void KeepBaseline(IProfileFileService files) => KeepOnce(files, Known);

        /// <summary>
        /// O destino escolhido no seletor é o próprio cofre? O Android pode dar ao mesmo arquivo outro
        /// endereço, e o Windows outras maiúsculas; o conteúdo cifrado nunca se repete em dois cofres
        /// gravados à parte.
        /// </summary>
        public bool IsStoredAt(string location, IProfileFileService files)
        {
            if (string.Equals(location, Location, StringComparison.OrdinalIgnoreCase))
                return true;

            try
            {
                var signature = files.ReadSignature(Location);
                return !string.Equals(signature, EmptyFileSignature, StringComparison.OrdinalIgnoreCase)
                    && files.ReadSignature(location) == signature;
            }
            catch (Exception)
            {
                // Um dos dois não se deixa ler (o recém-criado pelo seletor, por exemplo). Quem grava
                // confere o destino de novo e guarda o que houver nele.
                return false;
            }
        }

        /// <summary>
        /// Passa o perfil compartilhado a ter o conteúdo lido. O objeto é o mesmo: quem já o segura
        /// enxerga o conteúdo novo. False, sem trocar nada, se a memória mudou desde a leitura, se há
        /// outra alteração em andamento além de "own" ou se o cofre está sendo bloqueado: a assinatura
        /// continua a antiga, e a próxima gravação ou conferência encontra a mudança de novo.
        /// </summary>
        public bool TryAdopt(Profile profile, OutsideVersion read, VaultEdit? own = null)
        {
            VaultReloadedEventArgs reloaded;
            lock (_state)
            {
                if (_isFrozen || read.Revision != _revision || _edits.Any(edit => edit != own))
                    return false;

                reloaded = new VaultReloadedEventArgs(profile.Nome, profile.Settings);
                profile.Nome = read.Profile.Nome;
                profile.Boxes = read.Profile.Boxes;
                profile.Settings = read.Profile.Settings;
                Commit(KnownContent.Of(profile), read.Signature);
            }

            Reloaded?.Invoke(this, reloaded);
            return true;
        }

        /// <summary>O arquivo está lá, mas a senha não o abre ou o conteúdo não é um cofre inteiro.</summary>
        public static bool CannotBeOpened(Exception exception) =>
            exception is InvalidPasswordOrCorruptFileException or IncompatibleVaultFileException;

        /// <summary>
        /// Resolve a instância a partir dos parâmetros de navegação. Quem chega só com Location,
        /// Password e Signature ganha uma nova - a menos que a tela já esteja com aquele cofre: o
        /// Shell pode reaplicar os parâmetros da chegada ao voltar, e a senha deles pode já estar
        /// vencida. Sem Signature nenhum arquivo existente confere, e nada é gravado por cima.
        /// </summary>
        public static OpenVault? From(IDictionary<string, object> query, OpenVault? current, TimeProvider? clock = null)
        {
            if (query.TryGetValue(NavigationKey, out var shared) && shared is OpenVault vault)
                return vault;

            if (query.TryGetValue("Location", out var locationValue) && locationValue is string location
                && query.TryGetValue("Password", out var secretValue) && secretValue is string secret
                && current?.Location != location)
            {
                var signature = query.TryGetValue("Signature", out var value) ? value as string : null;
                return new OpenVault(location, secret, signature ?? string.Empty, clock);
            }

            return current;
        }

        private void Commit(KnownContent content, string signature)
        {
            lock (_state)
            {
                _known = content.At(signature, _clock.GetUtcNow());
                _revision++;
            }
        }

        private OutsideVersion Read(IProfileFileService files)
        {
            KnownContent known;
            int revision;
            lock (_state)
            {
                known = _known;
                revision = _revision;
            }

            var read = OpenOrKeep(files, known);

            // Também a versão que só foi lida aqui: ela pode ter o que este aparelho gravou antes, e o outro
            // aparelho pode não ter backup dela.
            if (known.IsMissingFrom(read.Profile, _clock.GetUtcNow().UtcDateTime))
                KeepOnce(files, known);

            return new OutsideVersion(read.Profile, read.Signature, IsKept(known)) { Revision = revision };
        }

        // Se o arquivo não abre, a memória pode ser o único lugar com a última versão íntegra, gravada aqui
        // ou não, e um bloqueio a leva embora.
        private ProfileOpenResult OpenOrKeep(IProfileFileService files, KnownContent known)
        {
            try
            {
                return files.Open(Location, _secret);
            }
            catch (Exception ex) when (CannotBeOpened(ex))
            {
                try
                {
                    KeepOnce(files, known);
                }
                catch (Exception)
                {
                    // Vale o erro de abertura. A versão segue na memória, e a próxima leitura tenta de novo.
                }

                throw;
            }
        }

        private void KeepOnce(IProfileFileService files, KnownContent known)
        {
            lock (_keeping)
            {
                if (known.Boxes is null || IsKept(known))
                    return;

                files.KeepVersion(Location, known.ToProfile(), _secret, known.Signature);
                lock (_state)
                    _keptSignature = known.Signature;
            }
        }

        private bool IsKept(KnownContent known)
        {
            lock (_state)
                return _keptSignature == known.Signature;
        }

        // Um horário à frente de agora é relógio que andou para trás: não dá para saber a idade.
        private List<IReadOnlyList<SecretBox>> RecentOwnBackups(DateTimeOffset now)
        {
            _ownBackups.RemoveAll(backup => backup.At > now || now - backup.At >= OwnBackupWindow);
            return _ownBackups.ConvertAll(backup => backup.Boxes);
        }

        private static SaveOptions Expecting(SaveBackup backup, string signature) =>
            new() { Backup = backup, ExpectedSignature = signature };

        // O último conteúdo lido ou gravado. Não muda depois de criado: a leitura do arquivo o compara
        // sem segurar a tela. Boxes null é o cofre cujos itens ainda não foram entregues.
        private sealed class KnownContent(
            string signature,
            DateTimeOffset syncedAtUtc,
            IReadOnlyList<BaseEntry>? boxes = null,
            string name = "",
            VaultSettings? settings = null)
        {
            public string Signature { get; } = signature;

            public DateTimeOffset SyncedAtUtc { get; } = syncedAtUtc;

            public IReadOnlyList<BaseEntry>? Boxes { get; } = boxes;

            private string Name { get; } = name;

            private VaultSettings Settings { get; } = settings ?? new VaultSettings();

            public static KnownContent Of(Profile profile) =>
                new(string.Empty, default, VaultMerge.Snapshot(profile.Boxes), profile.Nome, profile.Settings);

            public KnownContent At(string signature, DateTimeOffset syncedAtUtc) =>
                new(signature, syncedAtUtc, Boxes, Name, Settings);

            public Profile ToProfile() => new()
            {
                Nome = Name,
                Boxes = (Boxes ?? []).Select(entry => entry.Snapshot).ToList(),
                Settings = Settings,
            };

            // A nuvem pode devolver uma versão antiga, e o outro aparelho pode ter partido dela. Só o
            // favorito ou a marca da Lixeira diferente não é perda: a senha continua lá. Mas o item daqui
            // que lá só está vencido na Lixeira é: a próxima gravação o apaga.
            public bool IsMissingFrom(Profile read, DateTime nowUtc)
            {
                if (Boxes is null)
                    return false;

                if ((read.Nome ?? string.Empty) != (Name ?? string.Empty)
                    || JsonSerializer.Serialize(read.Settings) != JsonSerializer.Serialize(Settings))
                    return true;

                var expired = VaultTrash.Expired(read.Boxes, nowUtc);
                var there = read.Boxes.Select(TextOf).ToHashSet();
                var staying = read.Boxes.Except(expired).Select(TextOf).ToHashSet();
                return Boxes.Any(entry =>
                    !(VaultTrash.IsInTrash(entry.Snapshot) ? there : staying).Contains(TextOf(entry.Snapshot)));
            }

            // Um JSON antigo pode trazer null onde o editor grava vazio.
            private static (string, string, string, string, string) TextOf(SecretBox box) =>
                (box.BoxName ?? string.Empty,
                    box.Url ?? string.Empty,
                    box.User ?? string.Empty,
                    box.Pass ?? string.Empty,
                    box.Obs ?? string.Empty);
        }
    }
}
