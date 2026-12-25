namespace GDSB.MAUI.Services
{
    /// <summary>
    /// O cofre aberto: onde ele está e a senha que vale agora. A mesma instância passa de tela em
    /// tela pela navegação, para uma senha trocada numa não continuar antiga na outra. A senha não
    /// se lê de fora: só chega a quem vai gravar, no momento de gravar.
    /// </summary>
    public sealed class OpenVault
    {
        /// <summary>Nome do parâmetro de navegação que leva esta instância.</summary>
        public const string NavigationKey = "Vault";

        private readonly object _gate = new();
        private string _secret;

        public OpenVault(string location, string secret)
        {
            Location = location;
            _secret = secret;
        }

        public string Location { get; }

        /// <summary>Grava com a senha atual. Uma gravação por vez no mesmo cofre.</summary>
        public void Write(Action<string> save)
        {
            lock (_gate)
                save(_secret);
        }

        /// <summary>Grava com a senha nova e só passa a valer se a gravação não lançar.</summary>
        public void Rekey(string newSecret, Action<string> save)
        {
            lock (_gate)
            {
                save(newSecret);
                _secret = newSecret;
            }
        }

        /// <summary>
        /// Resolve a instância a partir dos parâmetros de navegação. Quem chega só com Location e
        /// Password ganha uma nova - a menos que a tela já esteja com aquele cofre: o Shell pode
        /// reaplicar os parâmetros da chegada ao voltar, e a senha deles pode já estar vencida.
        /// </summary>
        public static OpenVault? From(IDictionary<string, object> query, OpenVault? current)
        {
            if (query.TryGetValue(NavigationKey, out var shared) && shared is OpenVault vault)
                return vault;

            if (query.TryGetValue("Location", out var locationValue) && locationValue is string location
                && query.TryGetValue("Password", out var secretValue) && secretValue is string secret
                && current?.Location != location)
                return new OpenVault(location, secret);

            return current;
        }
    }
}
