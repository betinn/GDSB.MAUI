# Plano em execução

> Arquivo volátil: é o único de `.claude/projeto/` que muda a cada fase. O orquestrador lê antes de
> abrir uma fase e atualiza ao fechá-la.

O plano completo da rodada — contexto, decisões fechadas, plano macro, plano micro por fase
(arquivos a criar/alterar, regras e "Pronto quando") e protótipos visuais — vive no artifact:

**➜ https://claude.ai/code/artifact/5853da0c-5db1-4870-9ede-a758dd5f0439**

Ele é a fonte da verdade. `WebFetch` funciona nessa URL. **Leia a seção da fase antes de escrever
qualquer código**; aqui embaixo fica só o resumo.

Artifacts anteriores, como histórico:
https://claude.ai/code/artifact/f5f89a9f-0e1f-4144-9343-2a673d03adb7 (rodada 4 — app
multilíngue) ·
https://claude.ai/code/artifact/6bd2735a-f8fd-45ad-b7f3-4ff869c8de33 (rodada 3 — primeiro acesso
guiado e backups versionados) ·
https://claude.ai/code/artifact/00e12b9d-b9d9-4c72-9a4e-e111477c329d (rodada 2 — desbloqueio,
backups fora da pasta do cofre, edição de cofre).

## Rodada 6 — seis propostas aprovadas e abertura de cofre — **em andamento**

Prefixo de branch: **`seis-propostas`**. PRs **empilhados**: cada branch nasce da anterior e o PR
aponta para ela (o primeiro, para a `main`). O dono faz o merge na ordem; `build.yml` roda também
para PR cuja base é `seis-propostas/**`.

| # | Fase | Proposta | Status | PR |
|---|------|----------|--------|-----|
| 1 | Abrir cofre com qualquer MIME, por seletor e por "Abrir com" | correção | ✅ no #46 | [betinn/GDSB.MAUI#39](https://github.com/betinn/GDSB.MAUI/pull/39) (fechado) |
| 2 | Lista que abre, mostra e acha | M1 | ✅ no #46 | [betinn/GDSB.MAUI#40](https://github.com/betinn/GDSB.MAUI/pull/40) (fechado) |
| 3 | Editor que ajuda e não perde trabalho | M2 | ✅ no #46 | [betinn/GDSB.MAUI#41](https://github.com/betinn/GDSB.MAUI/pull/41) (fechado) |
| 4 | Bloqueio de verdade | M4 | ✅ no #46 | [betinn/GDSB.MAUI#42](https://github.com/betinn/GDSB.MAUI/pull/42) (fechado) |
| 5 | Cópia que sobrevive ao aparelho | M5 | ✅ no #46 | [betinn/GDSB.MAUI#43](https://github.com/betinn/GDSB.MAUI/pull/43) (fechado) |
| 6 | Avisar antes de sobrescrever | N4 | ✅ no #46 | [betinn/GDSB.MAUI#44](https://github.com/betinn/GDSB.MAUI/pull/44) (fechado) |
| 7 | Excluir com volta (lixeira) | M3 | ✅ no #46 | [betinn/GDSB.MAUI#45](https://github.com/betinn/GDSB.MAUI/pull/45) (fechado) |

Tudo sai na mesma versão, então o dono pediu um PR só:
[betinn/GDSB.MAUI#46](https://github.com/betinn/GDSB.MAUI/pull/46), contra a `main`. Os sete ficaram fechados sem merge, com o
detalhe e as revisões de cada parte.

### Regra acima de todas

Nenhum usuário perde dado. Nada grava por cima de um cofre sem backup do que estava lá, nem depois
de leitura que falhou ou veio parcial. v1 e v2 continuam abrindo. Retenção nova não apaga backup
antigo. **Nunca abrir, mover ou gravar um cofre real do dono**: teste usa cofre descartável.

### Decisões desta rodada

**Fase 1 — abertura**
- Quem decide se o arquivo serve é o **conteúdo**: `VaultFileInspector` (Infrastructure) classifica
  em v2, v1, versão mais nova, incompleto, vazio ou "não é cofre". Seletor e intent VIEW passam pelo
  mesmo ponto. Senha errada × arquivo adulterado continuam indistinguíveis.
- O `VIEW` do manifesto escrito à mão **nunca funcionou**: `.MainActivity` vira
  `gdsb.app.MainActivity`, classe que não existe (o nome real é `crc64….MainActivity`), e o app nem
  lia `Intent.Data`. Os filtros passam a ser `[IntentFilter]` na classe.
- Dois filtros. (a) extensão visível no caminho, qualquer MIME; (b) `content://` opaco (Drive não
  põe o nome no URI, logo `pathPattern` não casa) só para `application/octet-stream` e `video/mp2t`.
  Custo de (b): o GDSB aparece no "Abrir com" de binário genérico e de vídeo `.ts`. `*/*` sem
  caminho foi recusado: apareceria para qualquer arquivo. Se o Drive rotular com um terceiro tipo,
  o "Abrir com" não lista o app, mas o seletor dentro do app abre.
- Hipótese (não confirmada) do `video/mp2t`: detectores de MPEG-TS olham 0x47 no byte 0 e de novo no
  188. O byte 0 de cada v2 é `G` = 0x47; o 188 é ciphertext, 1 chance em 256 por gravação. Explica
  por que só alguns cofres são rotulados assim; a caixa da extensão seria coincidência.
- Arquivo que chega por VIEW nunca mexe no atalho de biometria de outro cofre.
- Limite dos filtros: o Android compara o caminho com caixa exata, e `mimeType` + `pathPattern` não
  aceitam expressão. Só `.gdsbx`, `.GDSBX` e `.Gdsbx` casam pelo caminho. Outra mistura com MIME fora
  do filtro (b) não lista o app no "Abrir com"; o seletor abre.
- Windows, conferido: `Package.appxmanifest` não declara associação de arquivo (nada a corrigir ali) e
  o filtro `.GDSBX` do seletor não distingue caixa.
- `IVaultFileSystem.Exists` só responde `false` com prova de que o arquivo não existe ou é recém-criado
  e vazio. "Não deu para saber" lança e aborta a gravação: antes virava gravação sem backup.
- Pendência para a fase 5: "recém-criado e vazio" no Android é o provedor informando tamanho 0, e um
  provedor pode informar 0 indevidamente num cofre já aberto. Com as opções de gravação da fase 5, só
  criar ou salvar em local novo aceita destino vazio; regravar cofre aberto sempre exige a leitura.
- Risco que já existia, também para a fase 5: a poda roda **antes** de gravar o cofre. Com retenção de
  1 versão e duas gravações interrompidas seguidas, o arquivo estragado expulsa o backup bom; e cada nova tentativa que falha guarda mais uma cópia e expulsa outra antiga. Poda e
  substituição passam a rodar só depois de a gravação dar certo.
- Arquivo recebido durante o prompt de digital impede abrir o cofre do atalho. No MAUI o
  `Window.Resumed` pode disparar antes do `onNewIntent`, então a ordem não protege.

**Fase 2 — lista e leitura**
- O link do site no card deixou de ser tocável; o site abre dentro do item. O destaque do termo no
  nome só existe no protótipo e ficou de fora.
- Toque no card é uma camada irmã **atrás** do conteúdo `InputTransparent`. Gesto no contêiner
  receberia também o toque da estrela e dos botões.
- A busca nunca olha a senha. "Mostrar grande" fecha em `Window.Stopped`, não em `Deactivated`: no
  Windows, desativar é justamente clicar na janela onde se vai digitar a senha.
- Defeitos da 1.1.0 corrigidos aqui: a limpeza da área de transferência nunca rodava no Windows
  (chamada fora da thread de tela, erro engolido) e desistia no Android em segundo plano.

**Fase 3 — editor**
- Defeito da 1.1.0 corrigido aqui: depois de trocar a senha mestra e voltar ao cofre, a próxima
  gravação usava a senha **antiga**. Local e senha do cofre aberto moram num objeto só, `OpenVault`,
  passado por referência na navegação.
- Qualquer saída do editor passa por um portão único (`VaultViewModel.LeaveEditorAsync`), que guarda
  a ação pendente e só a executa depois de salvar com sucesso ou descartar.
- Gravação que falha desfaz a mudança na memória e mantém o editor aberto com o que foi digitado.
- O atalho "Senha de banco" (só números, 6 dígitos) não é lembrado como última configuração: senão o
  próximo site ganharia 6 dígitos sem ninguém pedir.
- "Salvar e sair" ao fechar o app não copia a senha: a limpeza automática não chegaria a rodar.
- Medidor de força é estimativa local (tamanho, variedade, sequências e palavras comuns). Senha
  mestra fraca pede confirmação, nunca impede.

**Fase 4 — bloqueio**
- "Impedir capturas", intervalo da senha mestra e estado da biometria ficam em `Preferences`, não no
  `.GDSBX`: só a fase 7 muda o que é gravado no arquivo.
- Pedido periódico da senha mestra: padrão "Nunca"; quem atualiza não vê nada novo.
- O bloqueio espera a gravação em andamento (`WriteGate`), guarda o rascunho do editor em memória
  (`EditorDraftStore`) e só então encerra a sessão. No Android nada navega com o app em segundo
  plano: quem bloqueia é a volta. No Windows o cofre fecha mesmo minimizado, porque a janela pode
  reaparecer sem ser ativada (Win+D).
- A contagem de tela apagada começa ao mandar abrir, criar ou restaurar (`TrackOpening`), antes de o
  arquivo ser lido: nuvem lenta mais tela apagada abriria o cofre sem ninguém na frente.
- Depois do bloqueio o cofre continua escolhido na tela de senha (`LockNotice.File`): ter de procurar
  o arquivo a cada 2 minutos faria a pessoa desligar a proteção.
- Bloqueio sem ninguém por perto não pede biometria sozinho: reconhecimento facial reabriria o cofre.
- A cópia no Windows não usa `Clipboard.Flush`: ele deixaria a senha colável depois de fechar o app.
- Seletor do sistema aberto segura a contagem de parado por até 15 minutos (`PauseIdleCount`).
- Captura de tela no Windows não é oferecida: a miniatura do Alt+Tab continuaria mostrando o cofre.

**Fase 5 — backups**
- Um por hora: entre gravações da mesma hora, a versão mais recente **substitui** a anterior, mas só
  se foi criada pela regra nova (marca própria no `meta.json`). Backup antigo nunca é substituído.
- A limpeza roda no `Commit`, depois de o cofre estar gravado; `Store` só acrescenta. A ordem das
  versões é a de gravação (`Sequence`), não a data: o relógio do aparelho anda para trás.
- O que havia num destino escolhido agora é tratado como de **outro cofre**, mesmo que abra com a
  mesma senha (`BackupStoreMode.Foreign`, marca também no nome, `.ext.bak`): fora da rajada, da
  retenção e do `DeleteAllFor`. Só a pessoa o apaga, na tela de recuperação. Exceções: a última cópia
  que este cofre gravou ali e restaurar sobre o próprio cofre (`SaveOptions.RestoreOverItself`).
- **Backup é guardado por endereço, e o endereço pode trocar de cofre.** `VaultHistoryOwnership` decide de quem é
  o histórico antes de gravar; sem prova, ele vira `Foreign` (`ProtectHistory`). A confusão existe na 1.1.0.
- Nada automático (rajada, retenção, `DeleteAllFor`) apaga backup sem `IsProven` no `meta.json`. O que a 1.1.0
  guardou não tem o campo e é conferido um a um só quando for sair: abre com a senha e tem item em comum.
  Na dúvida, inclusive erro de leitura, vira `Foreign` e fica.
- Trocar a senha apagando os antigos exige `IProfileFileService.ProveBackups` **antes** da troca: depois dela os
  antigos não abrem mais, e nada os provaria.
- Conferir custa uma derivação de chave por backup: teto de 3 por gravação, rajada incluída. Só backup provado ocupa
  vaga, e nada sai antes de as vagas se encherem: a lista pode passar do limite por algumas gravações.
- **Não alargar a prova para ganhar tempo.** Registrar como conhecido o que veio de outro aparelho ao abrir, ou usar
  um backup já provado como elo entre gravações, foi tentado e desfeito: os dois punham ao alcance de "apagar os
  backups antigos" uma versão que a pessoa não viu, ou de outro cofre. O custo é um backup próprio a mais como alheio.
- Limite conhecido: dois cofres com a mesma senha, no mesmo endereço e com um item idêntico contam como um só.
- `SaveOptions.NewFile` só para destino escolhido agora no seletor: é o único caso em que destino
  vazio é aceito. `SaveOptions.Keep` para o que nenhuma gravação da mesma hora pode substituir
  (troca de senha, conteúdo vindo de fora).
- `ReportedSize` devolve `null` para "não sei". Num destino escolhido agora, leitura menor que o
  tamanho informado é falha do provedor, e nada é gravado; no cofre aberto, só a leitura vazia impede.
- Um `.bak` na pasta que não está no `meta.json` é incorporado à lista: pode ser a única versão íntegra.
- "Apagar os backups antigos" só roda depois de reler o cofre com a senha nova.
- Estado da cópia externa nas preferências (`ExternalCopyTracker`), por endereço do cofre. Cópia que
  ficou no aparelho não zera a contagem nem toma o lugar da que está fora; lugar desconhecido zera,
  com a nota de que o app não sabe. Arquivo de cópia que o app estragou ou deu a outro cofre fica
  "perdido", e o aviso volta mesmo sem alteração pendente.
- Apagar a tela com o seletor de destino aberto cancela a cópia.
- Favoritar não deixa versão, mas grava com cópia de segurança temporária, promovida a backup se a
  gravação falhar.

**Fase 6 — sobrescrita**
- Assinatura = SHA-256 dos bytes lidos. Alteração local = diferença entre o último estado
  sincronizado e o perfil em memória (não uma lista mantida à mão).
- Leitura que falha na conferência **aborta** a gravação.
- As telas dividem o mesmo `Profile` e o mesmo `OpenVault`. Toda mudança passa por `BeginChange()` **antes** de
  tocar no `Profile` (`PersistAsync` recebe a mudança como função), e a recarga só entra por `TryAdopt`,
  que recusa se algo mudou desde a leitura. Alterar o `Profile` fora disso faz a edição sumir com "salvo" na tela.
- Três locks no `OpenVault`, nesta ordem: `_file` só em segundo plano (dura a leitura da nuvem); `_keeping` (um
  backup por versão, sem esperar a nuvem); `_state` é curto e o único que a thread de tela pega.
- A versão que sai da tela e tem algo que o arquivo de fora não tem vai **sempre** para os backups antes da troca,
  e o app avisa. Filtrar por "gravada aqui" perde dado: basta o outro aparelho regravar por cima mantendo tudo, e a
  nuvem devolver depois a versão antiga.
- Ela ocupa vagas próprias (`BackupStoreMode.Replaced`, 10 por endereço), fora da rajada e da retenção escolhida: não
  conta nela nem expulsa backup comum. Só sai outra substituída, com a mesma prova de dono da fase 5. A marca vai
  também no nome do arquivo (`.sub`), para não virar backup comum se o `meta.json` se perder.
- Limite conhecido: voltar ao app com o tempo de bloqueio já vencido tranca antes de conferir o arquivo. Se a nuvem
  devolveu uma versão antiga nesse meio-tempo, a última daqui sai da memória sem ir para os backups, como ao fechar o
  app.
- Limite conhecido: num cofre de um item só, trocado no outro aparelho, nada liga os backups antigos ao conteúdo novo.
  Eles viram alheios, fora das 10 vagas, e só saem à mão.
- Limite conhecido: a 1.1.0 não conhece as vagas próprias. Se alguém voltar para ela, as substituídas disputam lugar com
  os backups comuns.
- Arquivo vazio depois de gravação falha só é resto daqui se a releitura logo após a falha o viu vazio.
- Mescla sem casamento certo mantém os dois. Nota só afirma "mudou no outro aparelho" quando dá para saber.

**Fase 7 — lixeira**
- Marca por item (`SecretBox.ExcluidoEm`, omitida quando nula), não lista separada: a versão 1.1.0
  ignora a chave e o item reaparece como normal, em vez de se perder.
- O leitor da 1.1.0 está congelado em `tests/GDSB.Infrastructure.Tests/Published110`, copiado do commit
  `fdc8b94`. Não o atualize: ele existe para provar que o aparelho desatualizado continua abrindo.
- Regra de prazo mora em `VaultTrash` (Domain). Data ilegível, no futuro ou anterior a 26/12/2026 é relógio
  errado e nunca vence. Fora isso, relógio errado em mais de 30 dias, para qualquer lado, ainda pode fazer o prazo
  vencer cedo; resta o backup.
- O vencido só sai quando a pessoa **salva um item** no editor, como o card diz. Excluir, restaurar, desfazer, excluir
  de vez, favorito, "Editar cofre" e junção de versões não o apagam: quem restaura um vencido pode querer os outros.
- Primeira marca no arquivo e exclusão definitiva pedem `SaveBackup.Keep`, salvo se um `Keep` da última hora
  já tem tudo o que sai (`VaultTrash.NeedsOwnBackup`): um por exclusão expulsaria os backups de outros dias.
- Restaurar um backup renova a marca do que já venceu.
- Limites conhecidos, nenhum com perda de item gravado:
  - `AnnounceMergedTrashAsync`: com um gêmeo idêntico já na Lixeira, juntar versões pode anunciar o gêmeo no lugar do
    item cuja exclusão foi recusada, e o que se digitava nele some com o aviso. Correção: exigir que a data do achado
    não seja anterior à daqui.
  - Um conflito ao restaurar um item esconde o aviso de "Desfazer" de outro, com o que se digitava nele.
  - Se a nuvem devolve uma marca mais antiga do mesmo item, ele pode voltar já vencido sem o aviso de versão guardada.
    O card avisa, e há backup antes de apagar.
  - Salvar no editor sem mudar nada, ou só a estrela, não leva os vencidos.

### Armadilhas desta rodada

- No Windows, filho `InputTransparent="True"` de contêiner com `CascadeInputTransparent="False"` não
  deixa o clique passar: a área fica morta. Build e teste não acusam; ponha o gesto no próprio filho.
- Na primeira vez que o Shell mostra a página, `OnAppearing` roda **antes** de `Window` ser preenchida.
  Assinar evento da janela só ali não assina nada: use também `OnPropertyChanged(nameof(Window))`.
- No Android, o botão e o gesto de voltar **não** consultam o `BackButtonBehavior` do Shell: chegam por
  `Page.OnBackButtonPressed`. Só a seta da barra usa o comando. Teste que chama o comando não pega isso.
- No Windows, conteúdo com `Margin` dentro de `ScrollView` sai cortado à direita: ponha o respiro como
  `Padding` de um `Grid` interno.
- `HorizontalOptions="Start"` com `MaximumWidthRequest` mede pelo conteúdo e espreme formulário.
- `Clipboard` só funciona na thread de tela no Windows. Fora dela falha, e em tarefa sem espera o
  erro some.
- Nesta máquina (Windows do dono) `net10.0-android` **compila**; o emulador não sobe (falta driver de
  hipervisor). Runtime de Android só com aparelho por USB, com `-p:ApplicationId=gdsb.app.teste` para não tocar no
  app do dono; sem aparelho, vai para o roteiro manual, dito como não testado.
- `[RelayCommand]` com parâmetro vindo do XAML recebe `string`.
- Com fases sobrepostas no mesmo diretório, contar teste do PR ali mente: monte a árvore só com os
  arquivos do PR num worktree e rode lá.
- `tests/GDSB.MAUI.Tests` só enxerga `Domain` e `ViewModels`: lógica nova mora em `ViewModels`.
- `App` e páginas são criadas uma vez por janela, mas os ViewModels são transient: assinar evento de
  singleton em ViewModel vaza. Quem assina é a página, em `OnAppearing`/`OnDisappearing`.
- O teclado virtual do Android não passa por `OnUserInteraction` nem `DispatchKeyEvent`.
- App em segundo plano no Android 10+ **não lê** a área de transferência, mas escreve.
- No Android, o mesmo arquivo tem dois endereços: Downloads devolve `raw:/storage/...` ao criar e `msf:<id>` ao
  escolher. Comparar endereço não prova nada; use `IVaultFileSystem.IsSameFile` (true, false ou `null` = não se
  sabe). O `false` só vale entre provedores locais, porque a nuvem pode abrir dois caches do mesmo documento.
- **O Google Drive no Android serve a última versão baixada** e só busca a nova uns 2 s depois de alguém ler, sem
  avisar. Conferir "mudou lá fora?" com uma leitura só dá falso "não mudou" e grava por cima do outro aparelho. Quem
  decide antes de gravar usa `ReadLatestSignature` / `LatestContentReader`, que relê por até 3 s. Limites que ficam:
  - mudança que chega nos 10 s seguintes a uma conferência, ou que o Drive leva mais de 3 s para buscar;
  - os dois lados editados com o tablet sem conexão: o Drive sobe a versão do tablet, e a outra só fica no histórico
    de versões do Drive;
  - `VaultCopyService.PutBack` pode devolver o conteúdo anterior por cima de uma gravação simultânea de outro aparelho.
- O teclado da Samsung ignora `IS_SENSITIVE` e continua sugerindo a senha depois de `ClearPrimaryClip` ou de um texto
  vazio. A limpeza grava antes um espaço; não remova por parecer redundante.
- Botão, chip e campo com texto usam `MinimumHeightRequest`, nunca `HeightRequest`: com a fonte do sistema grande o
  texto era cortado. O mínimo do estilo vence um `HeightRequest` menor.
- Limite conhecido: os backups são guardados por endereço, então o mesmo arquivo aberto por `raw:` e por `msf:`
  aparece com duas listas em "Recuperar de um backup".
- No Android, `Dispose` de objeto Java não chama `close()`: descritor de arquivo se fecha com `Close()`.
- No Android, `ScrollView` preenchendo um cartão centralizado estica o cartão até o fim da tela.
- Digitar no seletor de salvar o nome de um arquivo que já existe cria "nome (1)"; tocar no arquivo e confirmar
  "Substituir" entrega o próprio arquivo ao app.

## Rodada 4 — app multilíngue (pt-BR padrão + inglês) — **concluída**

| # | Fase | Depende de | Status | PR |
|---|------|------------|--------|-----|
| 0 | Contexto e plano | — | ✅ | — |
| 1 | Infra de idioma + seleção na home | — | ✅ | [#23](https://github.com/betinn/GDSB.MAUI/pull/23) |
| 2 | Migração do XAML restante | 1 | ✅ | [#24](https://github.com/betinn/GDSB.MAUI/pull/24) |
| 3 | Migração dos ViewModels | 1 | ✅ | [#24](https://github.com/betinn/GDSB.MAUI/pull/24) |
| 4 | Ajuda (`HelpTopics`) e tutorial | 1 | ✅ | [#24](https://github.com/betinn/GDSB.MAUI/pull/24) |
| 5 | Fechamento (revisão do inglês, README, contexto, build) | 2, 3, 4 | ✅ | [#24](https://github.com/betinn/GDSB.MAUI/pull/24) |

### Decisões fechadas com o usuário nessa rodada (não relitigar)

- Dropdown (`Picker`) na tela inicial, aplicando e gravando no próprio evento de mudança.
- A escolha sobrevive ao fechamento do app: `Preferences` (`gdsb.language`), lida na inicialização
  **antes do primeiro XAML** (em `MauiProgram`, depois de `builder.Build()` e antes de `App`).
- Troca ao vivo, sem reiniciar: cada texto é binding para o catálogo.
- Datas e números seguem o idioma; **nomes de arquivo continuam invariantes** (`VaultBackupNaming`).
- pt-BR é o idioma neutro, inglês é satélite. **Nunca definir `SatelliteResourceLanguages`.**
- Os nomes dos idiomas no dropdown nunca são traduzidos ("Português (Brasil)", "English (US)").
- Convenção de chave `Tela_Elemento` (PascalCase com `_`), prefixo `Common_` para o que aparece em
  mais de uma tela.
- Fora do catálogo de propósito: glifos e entidades (`?`, `*`, `&#9733;`, `&#9881;`, `&#8592;`, `👁`,
  a máscara `••••••••••`), números de chip, `CommandParameter`, ids de tópico (`vault.backups`), ids
  de amostra (`HelpVisual.BackupCard`), rotas (`"VaultPage"`), a marca `GDSB` e os endônimos.
- Fora do escopo: nome do app (`ApplicationTitle` continua "GDSB"), um terceiro idioma, e traduzir
  dados do usuário (nomes de cofre, de item, observações).

### Armadilhas que sobreviveram à rodada (valem para quem mexer nesses arquivos)

- **`Resources/HelpVisuals.xaml` é a que se esquece.** Seus 13 `DataTemplate` replicam telas reais e
  carregam cópias dos mesmos textos.
- **`HelpTopics.All` é materializado uma vez** no inicializador estático — precisa reconstruir a
  partir do catálogo, com cache por cultura. Os **ids** continuam constantes: são chave, não texto.
- **`HelpBlock.Value` é prosa** quando `Kind` é `Heading`/`Text` e **id de recurso** quando é
  `Visual` (aí a prosa está em `Caption`). Find/replace cego sobre `Value` corrompe o catálogo.
- **`CreateVaultPage` × `VaultSettingsPage`** são quase clones nos blocos PROTEÇÕES/BACKUPS (~20
  frases); **`VaultPage` duplica o cabeçalho inteiro** (compacto × largo). Mesma chave nos dois
  lugares, não uma por página.
- **`Picker.SelectedItem` semeado no construtor** com o valor real do serviço, e guarda de igualdade
  no handler `OnXChanged` — sem isso o dropdown abre em branco enquanto o estado está certo.
- **A ordem de aplicação da cultura no `MauiProgram` importa** (ver decisões acima).
- **Troca ao vivo depende de `SetLanguage` emitir `PropertyChanged("Item[]")` e
  `PropertyChanged(null)`** — cobre os dois caminhos do `BindingExpression` do MAUI. Só é
  verificável rodando o app. Plano B: `DynamicResource` + o serviço reescrevendo
  `Application.Current.Resources`.
- **`BackupItemViewModel` não é `ObservableObject`** — na troca de idioma quem reconstrói a coleção
  é o `BackupRecoveryViewModel`.

## Rodada 5 — zerar os warnings de compilação — **concluída**

Buildar/implantar/publicar pelo Visual Studio produz 522 warnings. O CI reproduz o número: os logs
dos jobs `build-android` e `build-windows` (run 33998740457) fecham em **521 warnings distintos**
(dedup por código + `arquivo:linha`). Dez códigos ao todo, e dois carregam 465 deles. O alvo da
rodada é **0**.

| Código | Qtd | Causa |
|---|---:|---|
| `XC0022` | 293 | `{Binding}` sem `x:DataType` — não existe nenhum `x:DataType` no projeto |
| `XC0103` | 172 | causa única: `TrExtension` sem `[AcceptEmptyServiceProvider]` |
| `CS8602` | 14 | deref de possível nulo em `Platforms/Android` e `Platforms/Windows` |
| `XC0025` | 10 | binding com `Source` explícito (`RelativeSource`/`x:Reference`) em `DataTemplate` |
| `CS0618` | 10 | `MainPage`, `DisplayAlert`, `FadeTo`, `TranslateTo`, `OpenableColumns` |
| `NU1608` | 9 | `.Ktx` do AndroidX fora da faixa dos pacotes base |
| `CS8604` | 7 | argumento possivelmente nulo em `Platforms/Android/Services` |
| `CS8625` `CS8603` `CS8600` | 6 | `FilePickerService` (Android e Windows), `BiometricUnlockService` |

Prefixo de branch da rodada: **`warnings-zero`**.

| # | Fase | Depende de | Warnings | Status | PR |
|---|------|------------|---------:|--------|-----|
| 0 | Contexto e plano | — | — | ✅ | — |
| 1 | `TrExtension` + NU1608 | 0 | −181 | ✅ | [#32](https://github.com/betinn/GDSB.MAUI/pull/32) |
| 2 | Nulabilidade nas camadas de plataforma | 0 | −27 | ✅ | [#35](https://github.com/betinn/GDSB.MAUI/pull/35) |
| 3 | APIs obsoletas (`CS0618`) | 0 | −10 | ✅ | [#35](https://github.com/betinn/GDSB.MAUI/pull/35) |
| 4 | `x:DataType` — páginas sem `CollectionView` | 0 | −211 | ✅ | [#36](https://github.com/betinn/GDSB.MAUI/pull/36) |
| 5 | `x:DataType` + `XC0025` — `VaultPage` e `BackupRecoveryPage` | 4 | −92 | ✅ | [#36](https://github.com/betinn/GDSB.MAUI/pull/36) |
| 6 | Trava por processo (agentes reportam warning) | 1–5 | ±0 | ✅ | [#36](https://github.com/betinn/GDSB.MAUI/pull/36) |

As fases 1, 2 e 3 não se cruzam e podem ir em paralelo; a 5 depende da 4. As fases 2 e 3
foram executadas em paralelo e entregues no mesmo PR, porque a sessão veio com branch designada
fixa (`claude/phases-2-3-parallel-9w1qq8`) em vez das duas branches `warnings-zero/fase*` que a
convenção do `entrega.md` prevê. As fases 4, 5 e 6 tiveram o mesmo desvio: a sessão veio com branch
designada fixa (`claude/plano-fases-4-5-finalizacao-20w27r`), então as três foram executadas em
sequência (5 depende de 4) e entregues num único PR, com um commit por fase na mesma branch.

Saldo depois da fase 1, relido dos logs do run 34002213953: `build-android` fecha em **335
warnings**, `build-windows` em **327**, e a união deduplicada por código + `arquivo:linha:coluna`
dá **338 distintos** — dois a menos que os 340 previstos. Zero `XC0103`, zero `NU1608` e, o que
importava conferir, **zero `NU1605`**: fixar as `.Ktx` não virou downgrade. Nenhum código novo
apareceu; o que sobrou é exatamente `XC0022`, `XC0025`, `CS0618`, `CS8600`, `CS8602`, `CS8603`,
`CS8604` e `CS8625`.

Saldo depois das fases 2 e 3, relido dos logs do run 34011866431 (PR #35): `build-android` e
`build-windows` fecham **os dois em 303**, e a união deduplicada por código + `arquivo:linha:coluna`
dá **303 distintos** — exatamente a projeção. **Zero `CS0618`** e **zero `CS86xx`**; o que sobra é
só `XC0022` (293) e `XC0025` (10), que é o passivo das fases 4 e 5. Nenhum código novo apareceu — em
particular, zero `XFC0045` e zero `XC0024`.

Saldo depois das fases 4, 5 e 6 (PR #36, head `3c579b5`): `build-android` e `build-windows` fecham
**os dois em 0 warnings**. Testes e SonarCloud Code Analysis verdes; Quality Gate: 0 New issues, 0
Security Hotspots, 0,0% Duplication on New Code. A rodada "warnings-zero" bate a meta: **521 → 0**.

Duas coisas que o CI corrigiu na medição, e que valem para quem contar warning por análise estática
daqui: a fase 2 deixou passar um `CS8604` em `FilePickerService.cs:122` (`Uri.ToString()` é anulável
no binding, herda de `Object.toString`), e o Sonar apontou um `?.` redundante no
`GetPrefs()?.Edit()?.Clear()?.Apply()` do `DisableAsync`. Os dois só apareceram depois do push.

### Decisões fechadas com o usuário nessa rodada (não relitigar)

- **`XC0025`**: refatorar `SecretBoxItemViewModel` e `BackupItemViewModel` para expor os comandos do
  ViewModel dono. Nada de `NoWarn`.
- **`NU1608`**: fixar os 9 `.Ktx` explicitamente nas versões que o workload já resolve
  (`Activity.Ktx 1.13.0.1`, `Collection.Ktx 1.6.0.1`, `Fragment.Ktx 1.8.9.3`, `Lifecycle.* 2.11.0.1`,
  `SavedState.SavedState.Ktx 1.5.0.1`). `Xamarin.AndroidX.Biometric` já está na última versão
  (1.1.0.33): bumpar não resolve.
- **`CS0618`/`MainPage`**: migrar para `override CreateWindow` nesta rodada, validando no aparelho.
- **Trava anti-regressão**: **não** é `TreatWarningsAsErrors`. É processo — `verificador`, `testes` e
  `entrega-pr` passam a reportar warning ao orquestrador, que planeja a correção (fase 6).

### Armadilhas desta rodada

- **`x:DataType` transforma o binding em binding compilado.** Nome de propriedade errado deixa de
  ser silêncio em runtime e vira **erro de build** (`XFC0045`/`XC0024`). É o ganho real da rodada e
  o risco: **só o CI compila XAML aqui**. Cada fase de XAML fecha com `build-android` **e**
  `build-windows` verdes.
- **`{loc:Tr Chave}` não é afetado por `x:DataType`**: `TrExtension.ProvideValue` devolve um
  `Binding` com `Source` próprio. Não encostar nesses 172 pontos.
- **Nenhum `<Style>` contém `{Binding}`** (conferido): `x:DataType` só é necessário na raiz das
  páginas/`ContentView` e em cada `DataTemplate`.
- **Os `ContentView` herdam o `BindingContext` de quem hospeda** — o `x:DataType` deles é o VM da
  hospedeira (`ItemEditorView` → `VaultViewModel`, `BiometricOptInView` →
  `BiometricOptInCoordinator`, `OnboardingView` → `OnboardingViewModel`).
- **Nulabilidade se corrige com guarda de verdade** (checagem + retorno/exceção com mensagem), nunca
  com `!`. `BiometricUnlockService` só ganha guarda: não encosta em chave, IV nem byte gravado.
