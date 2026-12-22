# Monteverso · API

Backend do Monteverso: ASP.NET Core com controllers, SignalR, Identity e EF Core para SQL Server. A plataforma hospeda **vários jogos de tabuleiro** de 2 a 16 jogadores. Ela cuida de contas, lobby, salas, fila, relógios, presença, desistência, empate por acordo, revanche, histórico e rating; cada jogo cuida só das próprias regras. O primeiro jogo é Damas. Consulte o [plano](./docs/plan.md) e as [evidências da implementação](./docs/batch-report.yaml), que descrevem a primeira versão, só com Damas.

## Organização do repositório

```text
mntz-games-api/
├── Monteverso.slnx
├── .config/dotnet-tools.json
├── src/Monteverso.Api/                  plataforma (web, banco, tempo real)
│   ├── Monteverso.Api.csproj
│   ├── Program.cs                       raiz de composição: registra os jogos
│   ├── appsettings.json
│   ├── appsettings.Development.json     (local, fora do Git)
│   ├── Platform/                        Accounts, Games, Lobby, Matches, Players, Ratings, Realtime
│   └── Infrastructure/
├── src/Monteverso.Games.Abstractions/   contrato IGame (sem dependências)
├── src/Monteverso.Games.Checkers/       Damas: CheckersGame e Domain/ (motor e Regras.md)
├── src/Monteverso.Games.Dixit/          Dixit: cartas, rodadas, pontos e votações
├── src/Monteverso.Ratings/              motor de rating (sem dependências)
│   └── docs/Regras.md
├── tests/
│   ├── Monteverso.GameRules.Tests/     regras de Damas e Dixit (xUnit)
│   └── Monteverso.IntegrationTests/
├── requests/                           exemplos HTTP para REST Client do VS Code
├── docs/
└── README.md
```

Este é um repositório independente do frontend. **Todos os comandos abaixo partem desta pasta**. A solução, os projetos de teste e as ferramentas não dependem de arquivos da pasta pai nem da localização do repositório do frontend.

Mantenha código executável em `src`, testes em `tests` e documentação em `docs`. As dependências seguem um sentido único:

- `Monteverso.Games.Abstractions` e `Monteverso.Ratings` dependem só do runtime .NET.
- Cada jogo (`Monteverso.Games.<Nome>`) depende só de `Monteverso.Games.Abstractions`: nada de EF Core, ASP.NET, banco ou de outro jogo.
- `Monteverso.Api` depende do contrato, do rating e dos jogos. Só o `Program.cs` nomeia um jogo concreto; o resto da plataforma usa `IGame`.

Os [testes de arquitetura](./tests/Monteverso.IntegrationTests/ArchitectureTests.cs) verificam essas regras em todos os jogos registrados. Os jogos são bibliotecas carregadas no mesmo processo da API, não serviços ou repositórios independentes. Não coloque projetos de teste dentro do projeto web: isso faria o SDK incluir seus fontes no build da aplicação. Os testes de integração resolvem o conteúdo da API pelo `ProjectReference` e pelo manifesto do `WebApplicationFactory`, sem subir diretórios do workspace manualmente.

## Subir localmente

Pré-requisitos: .NET 10 SDK e SQL Server acessível. Para confirmação de conta e recuperação de senha é necessária uma conta SMTP habilitada. Node e Yarn não são necessários para compilar ou testar a API. O cliente nunca recebe credenciais de infraestrutura.

1. Prepare o banco `mntz_games` no SQL Server e dê ao usuário da aplicação acesso **apenas a esse banco**. O [appsettings.json](./src/Monteverso.Api/appsettings.json) versionado é um modelo: todos os dados sensíveis (servidor, banco, usuário e senha SQL; host, usuário, senha e remetente SMTP) aparecem como labels no formato `{{NOME}}`. Para desenvolvimento, copie-o para `src/Monteverso.Api/appsettings.Development.json` (ignorado pelo `.gitignore` e excluído do publish) e substitua todos os labels pelos valores reais:

   ```powershell
   Copy-Item .\src\Monteverso.Api\appsettings.json .\src\Monteverso.Api\appsettings.Development.json
   ```

   Mantenha o `appsettings.Development.json` como cópia completa do `appsettings.json`: ao incluir uma nova chave no modelo, inclua-a também na cópia local. Na inicialização a API recusa qualquer label `{{...}}` não substituído em `ConnectionStrings` ou `Email` e informa as chaves pendentes. Em produção, forneça os valores reais por variáveis de ambiente (`ConnectionStrings__DefaultConnection`, `Email__Host`, `Email__UserName`, `Email__Password`, `Email__FromAddress`) ou pelo cofre do provedor; não publique `appsettings.Development.json`. **Troque quaisquer credenciais já compartilhadas**. `Email:UseSsl=false` na porta 587 **exige STARTTLS** antes da autenticação; `true` usa TLS implícito. O certificado do SMTP deve ser válido. Ajuste `Site:PublicUrl` se a origem pública não for `http://localhost:5173`.

2. Na raiz, restaure a ferramenta EF local, aplique as migrações e inicie a API:

   ```powershell
   dotnet tool restore
   $env:ASPNETCORE_ENVIRONMENT = 'Development'
   dotnet ef database update --project .\src\Monteverso.Api
   dotnet run --project .\src\Monteverso.Api
   ```

   A API escuta em `http://localhost:5080`; `GET /api/health` indica que o processo responde (não testa SMTP/SQL). Na inicialização a API verifica a configuração obrigatória, inclusive a presença da senha SMTP, para não aceitar cadastros com o envio desconfigurado. As migrações não são aplicadas automaticamente ao iniciar.
   As migrações `ProfileAvatars` e `ProfileBanners` adicionam os metadados da foto e do banner. Os arquivos ficam fora do SQL Server, no diretório configurado em `Storage:AvatarDirectory` (padrão `src/Monteverso.Api/App_Data/avatars`, ignorado pelo `.gitignore`; em produção, use um diretório fora do repositório).

3. Para jogar pela interface, inicie o frontend seguindo o README do repositório `mntz-games-front`, que pode estar em qualquer pasta. Por padrão ele usa `http://localhost:5173` e encaminha `/api` e `/hub` para `http://localhost:5080`. A integração é por HTTP/WebSocket, não por referências entre diretórios. `Site:PublicUrl` deve corresponder à origem pública da interface.

## Executar pelo VS Code

Instale a extensão C# (`ms-dotnettools.csharp`, também utilizada pelo C# Dev Kit) e conclua a configuração de SQL, do `appsettings.Development.json` e das migrações acima. O F5 usa o ambiente Development e não altera o banco.

- **Só a API:** abra este repositório, selecione **Monteverso: API** em Executar e Depurar e pressione **F5**. O [launch.json](./.vscode/launch.json) compila a API em Debug e inicia `http://localhost:5080`, com breakpoints C# e ambiente Development. Saídas e erros aparecem no Console de Depuração.
- **API e frontend juntos no workspace local:** abra a pasta pai `mntz-games`, que contém os dois repositórios e sua própria pasta `.vscode`. Selecione **Monteverso: API + Frontend** e pressione **F5**, sem abrir outro arquivo de workspace. O frontend precisa ter suas dependências instaladas com `yarn install --frozen-lockfile`.
- O Vite escuta em `http://localhost:5173` e abre a aplicação no navegador padrão quando estiver pronto. O VS Code depura os processos C# e Node, sem tentar anexar o depurador do navegador; isso evita erros de attach ao Edge. Encerrar a execução conjunta interrompe os dois servidores.

A configuração conjunta está em `.vscode/launch.json` e `.vscode/tasks.json` da pasta pai e é uma conveniência local, fora dos dois repositórios. Assume os clones lado a lado; se forem movidos, ajuste os caminhos nessa configuração. As configurações individuais de cada repositório e os builds continuam independentes. As portas 5080 e 5173 devem estar livres; o Vite não muda para outra porta silenciosamente.

## Contas e perfil

- Crie uma conta, confirme o email e entre. Para experimentar entre amigos, use duas contas em perfis de navegador diferentes.
- A confirmação de conta, a recuperação de senha e a troca de email enviam um email com um **código de 6 dígitos** e um botão; o endereço do link não aparece por extenso. O link do botão leva só um token aleatório (sem o email); a API guarda apenas o hash SHA-256 dele e encontra a conta por esse hash. Código e botão valem **15 minutos** e só funcionam uma vez, e cada novo email invalida o anterior. Após **5 códigos errados** é preciso pedir outro (o botão também deixa de valer). Repetir o clique em um link de confirmação já usado continua respondendo como confirmado, o que evita erro em cliques duplos e em leitores de link dos provedores. Um novo envio exige **60 segundos** de intervalo, com no máximo **5 emails por hora** por conta e finalidade.
- Na edição do perfil (`/profile/edit`), o jogador pode trocar ou remover a **foto** e o **banner**. A foto aceita PNG/JPEG de até 10 MB e 4096 × 4096 pixels, e é reduzida proporcionalmente para no máximo 1024 × 1024 pixels e menos de 2 MB. O banner aceita PNG/JPEG de até 15 MB, 5120 pixels por lado e 16 megapixels; o servidor faz um recorte 3:1 de até 1536 × 512 pixels e menos de 1,5 MB. Ambos são salvos em WebP sem guardar o original; avatares antigos continuam funcionando. Os arquivos ficam em `Storage:AvatarDirectory` (por padrão, `App_Data/avatars` sob o diretório de conteúdo da API). As URLs em `/api/avatars/` e `/api/banners/` têm cache imutável e mudam a cada substituição.
- Os uploads podem incluir os três campos multipart `cropX`, `cropY` (posição normalizada de 0 a 1000) e `cropZoom` (1000 a 3000, representando 1× a 3×). A foto é recortada em 1:1 e o banner em 3:1 antes da compressão, levando em conta a orientação da imagem; sem os campos, mantém-se o comportamento anterior.
- No fundo do perfil, o jogador pode escolher uma cor ou enviar uma imagem e ajustar sua intensidade de 0 a 100%. `POST /api/accounts/background` aceita a imagem e o campo multipart opcional `opacity`; `PUT /api/accounts/background/opacity` altera a intensidade sem reenviar a imagem. Imagens anteriores mantêm intensidade de 20%. Aplique as migrações `ProfileBackgrounds` e `ProfileBackgroundOpacity` antes de iniciar a nova versão da API.
- O **nome de jogador** é **único sem diferenciar maiúsculas de minúsculas** (coluna com collation `Latin1_General_100_CI_AS_SC` e índice único): `Ana`, `ANA` e ` ana ` são o mesmo nome. A API normaliza espaços, aceita até 80 caracteres e recusa caracteres de controle e de formatação invisíveis. `POST /api/accounts/name` responde `409` para nome em uso (o próprio nome, só com outra caixa, é permitido), e o cadastro (`/register`) aplica a mesma regra com um `409` que **não depende do email**, para não revelar quais emails existem. O nome é lido ao vivo em salas, mesas e histórico, então a troca aparece em todo lugar.
- **Perfil público**: `GET /api/players/{id}` devolve `id`, `name`, `avatarUrl`, `bannerUrl` e as preferências de fundo (nunca o email). Exige sessão e responde `404` para id desconhecido. O histórico de partidas do perfil está em [Jogar](#jogar).
- Troca de senha (`POST /api/accounts/password`): requer sessão e senha atual, conta erros para o bloqueio de tentativas, aplica a mesma política de senha do cadastro e recusa uma nova senha igual à atual. Após a troca, códigos pendentes são invalidados, a sessão atual continua ativa e as demais são encerradas na próxima revalidação do carimbo de segurança (aproximadamente 30 minutos).
- Troca de email (`POST /api/accounts/email`, exige sessão e a **senha atual**; erro de senha conta para o bloqueio de tentativas): envia o código de 6 dígitos e o botão ao **novo** endereço e responde `202`. Depois que a senha é validada, um endereço que já pertence a outra conta recebe `409` ("Esse email já está vinculado a outra conta.") e nada é enviado; isso revela a existência do email apenas para quem está logado e informou a senha correta. O email só muda em `POST /api/accounts/email/confirm`, com o `code` (exige a sessão do próprio jogador) ou o `token` do botão (funciona em outro navegador ou aparelho e repetir o clique continua respondendo sucesso). Valem as mesmas regras de 15 minutos, uso único, 5 tentativas, 60 s de intervalo e 5 envios por hora. O endereço é verificado de novo na confirmação (`409` se alguém o usou antes), o login passa a ser o novo email, os links de recuperação de senha pendentes são invalidados e o carimbo de segurança muda, o que encerra as outras sessões em até ~30 minutos.
- A migração `AccountProfileChanges` adiciona o destino do desafio de troca de email e o índice único do nome de jogador; se já existirem nomes repetidos (ignorando maiúsculas), ela os renomeia antes de criar o índice: mantém o nome da conta com email confirmado (ou, no empate, de menor `Id`) e acrescenta um espaço e os 8 primeiros caracteres do `Id` às demais (`ANA` → `ANA 5f152842`), com `-2`, `-3`… se esse nome já existir, de modo que a renomeação nunca colide com outra conta nem com outro nome gerado, e respeitando o limite de 80. O `Down` não restaura os nomes antigos. Faça backup antes de aplicá-la e reinicie a API depois.

## Jogar

A plataforma guarda o estado que o jogo devolve, controla quem é aguardado e por quanto tempo, e entrega a cada pessoa somente o que o jogo permite ver. As regras específicas, inclusive as exceções às regras de saída e tempo, estão em [Damas](#damas) e [Dixit](#dixit).

### Catálogo

- `GET /api/games` lista os jogos registrados em ordem de nome, com `id`, `name`, `modeLabel` (como a interface chama os modos; em Damas, "Ritmo"), `modes`, `categories`, `agreedDraws` e `favorite` (da conta atual, sempre `false` sem sessão). Cada modo traz `id`, `name`, `category`, `clock` (`initialMs` e `incrementMs`; `null` sem relógio), `minSeats`, `maxSeats` e `queueSeats`.
- `PUT /api/games/{game}/favorite` adiciona o jogo aos favoritos da conta e `DELETE` no mesmo endereço o remove. Ambos exigem sessão, são idempotentes e retornam `204` (`400` para jogo desconhecido). A alteração notifica as sessões da mesma conta. Aplique a migração `FavoriteGames` antes de iniciar a nova versão da API.
- Um modo sem `category` é casual: não vale rating e a fila não usa MMR. Modos com a mesma categoria compartilham o rating.
- Um jogo ou modo desconhecido responde `400` ("Jogo desconhecido." ou "{modeLabel} desconhecido.").

### Lobby, fila e salas

- `GET /api/lobby` devolve `{ queue, room, matchId, last }`: o ticket da fila, a sala ou proposta atual, a partida em andamento e `last`, com `{ game, mode }` da partida mais recente da conta (em andamento ou encerrada; `null` sem partidas). Entrar na fila ou em uma sala sem jogar não muda `last`.
- **Fila**: `POST /api/lobby/queue` com `{ game, mode }` entra (ou renova o mesmo ticket) e `DELETE /api/lobby/queue` sai. Cada par jogo/modo tem sua fila, que forma mesas de `queueSeats` jogadores. O ticket mais antigo é a âncora e procura o grupo com a menor diferença de MMR na categoria; a diferença aceita começa em 100 e cresce 5 por segundo de espera da âncora, e após 90 segundos qualquer grupo serve. Em modos casuais e antes da primeira temporada vale a ordem de chegada. Enquanto a temporada anterior tiver partidas abertas na categoria, a fila aguarda.
- **Proposta da fila**: o grupo formado recebe uma proposta (`room.proposal = true`) que não revela os outros jogadores. Cada um confirma em **60 segundos** com `POST /api/lobby/ready` ou recusa com `POST /api/lobby/decline`. Quando todos confirmam, a partida começa. Quem recusa ou deixa o prazo passar sai da fila; quem confirmou volta a ela com o horário original de entrada.
- **Salas**: `POST /api/lobby/rooms` com `{ game, mode, seats?, public }` cria uma sala com `seats` lugares (entre `minSeats` e `maxSeats`; padrão, o máximo do modo). O link leva um código de 48 caracteres hexadecimais e vale enquanto o anfitrião estiver na sala: até **1 dia** na sala por link, enquanto a sala pública expira como a fila, depois de 90 segundos sem presença do anfitrião. Antes de entrar, `GET /api/lobby/rooms/{code}` mostra anfitrião, jogo, modo, lugares e membros (`410` se a sala não existir mais). `POST /api/lobby/rooms/{code}/join` entra e `DELETE /api/lobby/room` sai; se quem sai é o anfitrião, a sala fecha. `GET /api/lobby/rooms?game=` lista até 50 salas públicas com lugar livre, da mais antiga para a mais nova.
- **Totais por jogo**: `GET /api/lobby/rooms/counts` é público e retorna apenas os totais por identificador, por exemplo `{ "damas": 2 }`. Jogos ausentes têm zero salas abertas. A contagem não tem o limite de 50 da lista e considera apenas salas públicas com anfitrião ativo, lugar livre e sem confirmação em andamento.
- **Início de uma sala**: com pelo menos `minSeats` membros, o anfitrião chama `POST /api/lobby/room/start` e os demais confirmam com `ready` em 60 segundos. Quem não confirma sai da sala, e o anfitrião pode iniciar de novo. Se o anfitrião recusar (`decline`), a confirmação é cancelada; se outro membro recusar, ele sai da sala.
- **Exclusividade**: cada jogador fica em uma fila ou sala por vez e em uma partida por vez. Entrar em uma sala pelo link sai da fila e de outra sala; para entrar na fila ou criar uma sala, cancele antes a espera atual (senão, `409`).
- **Presença no lobby**: a interface chama `POST /api/lobby/presence` periodicamente. Ticket e lugar em sala expiram depois de **90 segundos** sem renovação, exceto o anfitrião da sala por link. Partidas, salas e tickets ficam no banco e sobrevivem ao reinício da API.

### Mesa

- Os lugares são sorteados quando a partida começa. `GET /api/matches/{id}` devolve a mesa: `game`, `gameName`, `mode`, `modeName`, `category`, `seat` (o lugar de quem lê), `seats`, `state` (o que o jogo mostra a quem lê, sem informação privada dos outros), `version`, `serverNow`, `graceMs`, `finishedAt`, `reason`, `agreedDraws`, `rematchId`, `rematchDeclined`, `canRematch` e `rating`. Cada item de `seats` traz `seat`, `id`, `name`, `avatarUrl`, `clockMs`, `awaited`, `online`, `abandonMs`, `left`, `abandoned`, `place`, `outcome`, `drawOffered`, `drawDeclined`, `rematch` e `score`.
- **Jogadas**: `POST /api/matches/{id}/actions` com `{ action, version? }`, em que `action` é o JSON definido pelo jogo. Com `version`, uma mesa que mudou desde a leitura responde `409` ("A partida mudou. Atualize a mesa."). Jogada fora de hora responde `409`; jogada inválida ou malformada, `422`. Tempo, desistência, empate e abandono são resolvidos no servidor. Fechar a aba não pausa a partida; ao voltar, o cliente consulta o estado oficial.
- **Tempo**: o jogo pode aguardar vários lugares ao mesmo tempo (ações simultâneas). Em modos com relógio, cada lugar aguardado consome o próprio tempo e ganha o incremento ao concluir a vez. Um jogo também pode dar um prazo por fase em vez de relógio de xadrez.
- **Carência**: se a partida começa aguardando um lugar com relógio, o relógio só desconta depois da carência do jogo (`graceMs`; padrão de **5 segundos**), para compensar quem demora a carregar a mesa. Vale também na revanche.
- **Presença**: o jogador está **online** enquanto tem a conexão SignalR aberta ou leu a partida nos últimos 10 segundos. Fechar a conexão o marca offline na hora; uma queda de rede é percebida pelo SignalR em até ~30 segundos. Um lugar aguardado que fica offline perde por **abandono** depois da tolerância de reconexão do jogo (padrão de **60 segundos**), contada do início da espera ou da desconexão, o que vier depois; `abandonMs` informa o prazo. Se o relógio acabar antes ou no mesmo instante, vale a derrota por tempo. O hub `/hub` só avisa que algo mudou (`Refresh`); o cliente lê o estado pela API. A presença fica em memória, o que exige uma única instância da API.
- **Saída**: `POST /api/matches/{id}/resign` desiste. Se resta um jogador, a partida termina (`Desistência` ou `Abandono por desconexão`); com mais, o jogo decide se ela continua. Quem saiu fica em último lugar, com derrota.
- **Empate por acordo** (só em jogos com `agreedDraws`): `POST /api/matches/{id}/draw` oferece ou aceita, e a partida empata quando todos que ainda jogam ofereceram. `POST /api/matches/{id}/draw/decline` recusa; depois de uma recusa, ninguém oferece de novo antes da próxima jogada.
- **Revanche**: até **10 minutos** após o fim, `POST /api/matches/{id}/rematch` pede a revanche. O último pedido cria a nova partida (`rematchId`) com os lugares rotacionados em um (em duelos, as cores se invertem), desde que todos estejam online e ninguém esteja em outra partida. `POST /api/matches/{id}/rematch/decline` recusa, e `canRematch` indica se ainda cabe pedir. O prazo fica em `Platform/Matches/MatchRules.cs`.
- **Placar** (`score`, nas partidas encerradas): soma as partidas encerradas do mesmo jogo com exatamente os mesmos jogadores, em qualquer lugar. Cada partida vale 1 ponto, dividido entre os primeiros colocados (num empate entre dois, 0,5 para cada).
- **Espectadores**: outras contas podem abrir partidas **encerradas** pelo link, com `seat: null` e sem presença, ações, revanche ou rating. Partidas em andamento e comandos são restritos aos participantes (`404` para os demais).

### Histórico

`GET /api/players/{id}/history` devolve `{ items, hasNext }` com até 10 partidas encerradas por página, da mais recente à mais antiga. Aceita `page` (começa em 1), `game` (id do jogo, por exemplo `damas`), `search` (trecho do nome de qualquer adversário) e `againstMe=true` (somente partidas em que o usuário da sessão enfrentou o dono do perfil). Cada item traz `game`, `gameName`, `mode`, `modeName`, `category`, o lugar, a colocação e o resultado (`win`, `draw` ou `loss`) do dono do perfil, `reason`, `finishedAt` e os `opponents` em ordem de lugar. O histórico próprio usa o mesmo endpoint com o id da conta. Exige sessão e responde `404` para id desconhecido. Se um jogo sair do catálogo, suas partidas continuam no histórico, identificadas pelo id.

### Damas

- No lobby, escolha o ritmo: **3+0, 3+2, 5+0, 5+3, 10+0, 10+5 ou Sem limite**. Em `3+2`, cada jogador começa com três minutos e ganha dois segundos ao concluir uma jogada. `Sem limite` não usa relógio; a desconexão ainda pode encerrar a partida por abandono. Cada ritmo tem sua fila, e o rating é por categoria (Bullet, Blitz, Rápidas e Clássicas); veja [ritmos e categorias](./src/Monteverso.Games.Checkers/Domain/Regras.md#competição-online).
- O lugar 0 joga com as brancas. Selecione a peça e os pousos em sequência; a ação é `{ "path": [...] }` com as casas da trajetória, e o servidor só aceita uma trajetória legal completa da posição atual. O `state` traz o tabuleiro, de quem é a vez, os lances legais (só para quem joga) e o histórico de lances com a trajetória e se houve captura.
- Damas permite empate por acordo e usa as tolerâncias padrão: 5 segundos de carência e 60 segundos para reconectar.
- O [perfil de regras](./src/Monteverso.Games.Checkers/Domain/Regras.md) identifica o regulamento brasileiro utilizado, como são contadas repetições e finais empatados, e quais procedimentos presenciais não se aplicam a uma partida online.

### Dixit

- `dixit`: `casual`, `casual-tempo`, `ranqueada` e `ranqueada-tempo`. A fila reúne 4 jogadores para 30 pontos. Salas aceitam 3 a 8 jogadores e metas de 20, 30, 45, 60 ou 100 pontos. As variantes exclusivas de sala têm `baseModeId` e sufixo de pontuação (ex.: `ranqueada-tempo-45`). `targetScore` é a meta; `phaseClock` descreve os prazos, sem relógio cumulativo. Todas as ranqueadas usam `Geral`.
- A criação sorteia o narrador e a semente pública `boardSeed` do percurso. Em `colors` todos têm **30 s completos**, mesmo sem relógio, para escolher ou trocar de cor (`action: { "kind": "color", "color": 3 }`, índice de 0 a 9). O cliente omite `version` nessa fase simultânea; a mesa rejeita cores já ocupadas e sorteia, sem repetição, as que faltarem em `colorEndsAt`.
- Em `deal`, a distribuição ou reposição percorre os lugares ativos, uma carta por vez a partir do narrador. São 6 das 84 cartas por pessoa, ou 7 com 3 jogadores. `deal.order`, os tempos de animação, `handCounts`, `deckCount`, `discardCount` e `plays` permitem animar sem expor cartas de outras mãos. Se faltar carta, a distribuição indica em `shuffleAfter` quando reembaralhar o descarte.
- Em `clue` envie `{ "kind": "clue", "cards": [12], "clue": "Amanhecer" }`. Em `play` os demais enviam `{ "kind": "play", "cards": [7] }` (duas cartas distintas com 3 jogadores). Em `vote`, após a mistura, envie `{ "kind": "vote", "card": 12 }`. Use os IDs recebidos, não a posição visual. O narrador não vota e ninguém vota em carta própria. `hand`, `own` e `vote` são privados.
- Para enviar cartas ou votos simultaneamente, inclua `clueAt` na ação `play` ou `vote`, copiando `plays[0].at` sem arredondar, e omita `version`. Assim uma jogada de outro participante não invalida a sua, mas uma pista diferente gera `409`. Em mesas antigas sem esse horário, use `version`.
- Ao último voto, `previous` e `history` mostram autorias, votos, ganhos e bônus. Se todos ou ninguém acertar, cada não narrador ganha 2. Caso contrário, narrador e acertadores ganham 3 (4 com 3 jogadores). Cada voto recebido por um não narrador vale mais 1. Em `reveal` a mesa mantém as cartas e reserva 750 ms por voto, depois **10 s** de `resultsAt` a `endsAt`. Só então recolhe as cartas, gira a narração e repõe as mãos. Na rodada final, a classificação fica definida já no último voto: todos que alcançarem a meta empatam em primeiro, sem truncar os pontos em `scores`.
- Com relógio: 90 s para a pista **após a distribuição**, 60 s para entregar **a partir da pista**, sem depender da confirmação local, e 45 s para votar. Com `voteOnAbandonment`, esgotar o prazo individual ou ficar 60 s desconectado enquanto aguardado habilita a proposta de eliminação, sem derrota automática.
- Para um lugar atrasado, envie `{ "kind": "warn", "target": 2 }`, aguarde 15 s e confirme com `{ "kind": "open", "target": 2 }`. O proponente vota sim. Os demais, exceto o alvo, têm 15 s para enviar `{ "kind": "ballot", "target": 2, "yes": true }`. A maioria absoluta dos elegíveis elimina. Se falhar, espere 60 s; cada falha reduz o mínimo em um, até 1, para o mesmo atraso. A jogada do alvo cancela a proposta.
- A primeira saída individual (`/resign` ou eliminação) conta como abandono. Na ranqueada, os demais empatam em primeiro e o abandono recebe a penalidade de rating. Na casual, com ao menos 3 restantes, a rodada incompleta é anulada e a maioria pode continuar em até 30 s (`{ "kind": "ballot", "target": null, "yes": true }`). Sem maioria ou com menos de 3, os restantes dividem a vitória. Saídas posteriores não recebem penalidade. `/draw` propõe ou aceita a desistência coletiva: unanimidade encerra sem rating; `/draw/decline` recusa.

### Migração para vários jogos

A migração `MultiplayerGames` substitui as tabelas exclusivas de Damas pelo modelo genérico **sem descartar dados**:

- partidas: brancas viram o lugar 0 e pretas o lugar 1, o estado passa a guardar a posição e os lances, e a categoria é calculada pelo ritmo;
- convites: viram salas por link de 2 lugares, com o mesmo anfitrião e o mesmo código;
- tickets da fila: mantêm o horário de entrada;
- ratings: passam a usar o id `damas` em vez do nome do jogo.

Faça backup e pare a API antes de aplicá-la. O `Down` **perde dados** que o modelo anterior não representa: partidas de outros jogos ou com outro número de lugares, salas públicas, salas com convidados e propostas pendentes. O teste `LegacyMigrationTests` aplica a migração sobre dados do modelo anterior e confere a conversão e a reversão.

Partidas iniciadas antes da migração `MatchMoves` têm o histórico de lances vazio.

## Adicionar um jogo

Um jogo é uma biblioteca só com as regras; a plataforma faz o resto. Use [Damas](./src/Monteverso.Games.Checkers/CheckersGame.cs) como exemplo de duelo e o [BidsGame](./tests/Monteverso.IntegrationTests/BidsGame.cs) dos testes como exemplo de 3 a 5 jogadores, com ações simultâneas, informação secreta, sorteio, prazo por fase e partida que continua depois que alguém sai.

1. Crie `src/Monteverso.Games.<Nome>` (biblioteca `net10.0`) referenciando **somente** `Monteverso.Games.Abstractions` e inclua-a no `Monteverso.slnx`.
2. Derive de `Game<TEstado, TAcao>` e implemente `Info`, `Start`, `Act`, `Timeout` e `View`. Implemente também `Leave` se a partida puder continuar quando alguém sai de uma mesa com 3 ou mais jogadores.
3. Em `Info`, declare o `GameInfo`: id (slug minúsculo de até 32 caracteres e **permanente**, porque fica gravado em partidas, salas e ratings), nome, rótulo dos modos, modos e categorias de rating. Cada `GameMode` tem id permanente, nome, categoria (`null` para casual), relógio opcional e `MinSeats`, `MaxSeats` e `QueueSeats` entre 2 e 16. Ajuste `ReconnectWindow`, `FirstTurnGrace` e `AgreedDraws` se os padrões (60 s, 5 s e sem empate por acordo) não servirem.
4. Registre o jogo no `Program.cs` com `builder.Services.AddSingleton<IGame, NomeGame>()` e adicione o `ProjectReference` em `Monteverso.Api.csproj`. Nada mais muda na API: catálogo, lobby, mesa, histórico e rating funcionam pelo contrato. Uma definição inválida impede a API de iniciar.
5. No frontend, crie o cliente do jogo com o mesmo id (veja o README do `mntz-games-front`).
6. Adicione testes de regras em `tests/Monteverso.GameRules.Tests`; reserve `tests/Monteverso.IntegrationTests` para fluxos que integrem a plataforma com serviços externos.

Regras do contrato (`src/Monteverso.Games.Abstractions`):

- O jogo é um singleton sem estado. Cada chamada recebe o estado e devolve um `GameStep` com o novo estado, os lugares aguardados e, ao terminar, um `GameEnd` com colocação e resultado de cada lugar (`Winner`, `Draw` e `Ranked` cobrem os casos comuns; colocações empatadas se repetem, como 1, 1, 3). Uma partida ativa só pode ficar sem lugares aguardados quando `Schedule` informa um prazo futuro da mesa. Use `GameStart.Now` ou `GameContext.Now` como referência. Ao vencer esse prazo, `Timeout` recebe `Seat = -1`.
- O estado é gravado em JSON com os nomes das propriedades em PascalCase: renomear ou remover uma propriedade exige migrar as partidas gravadas. As ações chegam em camelCase, e uma ação malformada vira `422`. Recuse jogadas com `GameRuleException`: `409` quando `conflict` é verdadeiro (por exemplo, fora de hora) e `422` nos demais casos.
- Esconda a informação privada em `View`, que recebe o lugar de quem lê (`null` para espectadores) e se a partida terminou. O estado completo nunca vai ao cliente.
- Para ações simultâneas, devolva vários lugares em `Awaiting`. Para prazo por fase, use `Timers`, que dão um tempo novo a lugares específicos. `TurnEnded` controla o incremento do relógio quando o mesmo lugar continua aguardado. `Timeout` deve parar de aguardar o lugar ou dar-lhe um novo prazo; com relógio de xadrez, o tempo daquele lugar acabou para o resto da partida.
- Sorteie (cartas, dados, ordem) só com o `IGameRandom` recebido em `Start` e no contexto, nunca com um `Random` próprio: os testes trocam o sorteio para torná-lo previsível.
- Não remova jogos nem modos que já tenham partidas gravadas: essas mesas deixariam de abrir. O histórico continuaria listando-as pelo id.

## Rating e temporadas

Consulte o **[regulamento geral de rating](./src/Monteverso.Ratings/docs/Regras.md)** para as fórmulas, exemplos e casos de fronteira. Os [ritmos, categorias e critérios de abandono de Damas](./src/Monteverso.Games.Checkers/Domain/Regras.md#competição-online) pertencem ao jogo.

Aplique as migrações até `RatingCentersAndStandings` antes de iniciar a nova versão da API. **Nenhuma temporada é iniciada pela migração.** Antes da primeira, a fila usa ordem de chegada e as partidas não valem pontos. Partidas da fila, de salas e revanches contam na temporada vigente no instante de encerramento, inclusive quando o servidor processa um prazo vencido depois da virada. A migração não recalcula MMR, PDL ou resultados anteriores. Ela recupera a data de desempate de Damas quando há histórico completo desde a quinta partida. Registros antigos sem data verificável ficam antes dos novos e empatam por identificador até a próxima mudança visível.

- `GET /api/players/{id}/ratings/{game}`: progresso público do jogador em cada categoria do jogo (`404` para jogo desconhecido).
- `GET /api/games/{game}/ranking?category=&page=`: classificação da temporada em uma categoria; sem `category`, a primeira categoria do jogo. Jogos sem categorias respondem `404`.
- `GET /api/seasons/current`, além do início e do fim da temporada pelos administradores (veja abaixo).

### Integração com os jogos

O [motor de rating](./src/Monteverso.Ratings/RatingEngine.cs) é uma biblioteca .NET sem dependências da API, de jogos ou de banco. Os jogos também não conhecem o rating: só declaram categorias e indicam a categoria de cada modo. A plataforma pontua qualquer partida de modo com categoria em [MatchRatings](./src/Monteverso.Api/Platform/Ratings/MatchRatings.cs), uma vez por mesa: todos os participantes usam os valores **anteriores** à partida, nunca um cálculo por adversário.

1. A categoria é a do modo, gravada na partida quando ela é criada. Um jogo com rating único declara uma só categoria estável (por exemplo, `Única`) para todos os modos, mesmo com relógios diferentes. O motor não conhece jogos, relógios ou categorias.
2. Sob o bloqueio da partida, a temporada é escolhida pelo instante de encerramento. [RatingHistory.Load](./src/Monteverso.Api/Platform/Ratings/RatingHistory.cs), dentro da transação, é usado tanto na fila quanto no resultado. Ele recupera a experiência do mesmo jogador, jogo e categoria, cria o estado inicial ou aplica `anterior.NextSeason(centros)` com um centro por virada, em ordem cronológica. Não cria classificações para temporadas puladas.
3. Cada `Participant` recebe o estado, `RatingGames` (total de partidas anteriores **desse rating**, somando as temporadas até a atual), a colocação do lugar (1 é a melhor, com empates permitidos), o resultado (`Win`, `Draw` ou `Loss`) e se houve abandono. `RatingState.Games` conta apenas a temporada atual. No 1x1, resultado e colocação devem concordar. No multiplayer, pessoas na mesma colocação podem ter resultados diferentes; o abandono exige derrota e última colocação, o que a mesa garante a quem sai.
4. `RatingEngine.Calculate(participantes)` é chamado uma vez. O novo `State` privado é gravado com `PlayerRating.Apply(estado, instanteDeEncerramento)` junto com o resultado da partida, na mesma transação. `PdlChange` é a variação para exibição, não uma instrução para somar pontos. `State` nunca vai ao cliente.

Cada lugar guarda somente o resumo público do seu resultado (`rating` na mesa). A leitura histórica usa esse resumo, nunca o rating atual. O lobby escolhe adversários; o motor não acessa a fila.

### Primeiro administrador

Crie e confirme a conta normalmente. No banco da aplicação, identifique o `Id` da conta em `AspNetUsers` e substitua o marcador abaixo. Execute como responsável pelo banco. A aplicação não concede permissões pelo cadastro nem pelo nome do jogador.

```sql
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @userId nvarchar(450) = N'ID_DA_CONTA_CONFIRMADA';
IF NOT EXISTS (SELECT 1 FROM AspNetUsers WHERE Id = @userId AND EmailConfirmed = 1)
    THROW 50001, 'Conta confirmada não encontrada.', 1;
IF NOT EXISTS (SELECT 1 FROM AspNetRoles WHERE NormalizedName = N'ADMIN')
    INSERT INTO AspNetRoles (Id, Name, NormalizedName, ConcurrencyStamp)
    VALUES (NEWID(), N'Admin', N'ADMIN', NEWID());
DECLARE @roleId nvarchar(450) = (SELECT Id FROM AspNetRoles WHERE NormalizedName = N'ADMIN');
IF NOT EXISTS (SELECT 1 FROM AspNetUserRoles WHERE UserId = @userId AND RoleId = @roleId)
    INSERT INTO AspNetUserRoles (UserId, RoleId) VALUES (@userId, @roleId);
COMMIT;
```

Saia e entre novamente para renovar o papel `Admin` no cookie do Identity. Em **Ranking → Configurações da temporada**, clique em **Iniciar temporada**. A data final é opcional e pode ser definida ou alterada enquanto a temporada estiver aberta. O último dia é inclusivo (Brasília). A API já grava o início da sucessora à meia-noite do dia seguinte; não depende de um processo agendado. Veja [exemplos HTTP](./requests/ratings.http).

### Regras de classificação

- [Independência dos ratings](./src/Monteverso.Ratings/docs/Regras.md#1-independência-dos-ratings), [MMR e fator K](./src/Monteverso.Ratings/docs/Regras.md#4-mmr-e-fator-k) e [pareamento](./src/Monteverso.Ratings/docs/Regras.md#6-pareamento-por-mmr).
- [MD5](./src/Monteverso.Ratings/docs/Regras.md#7-md5-e-primeira-classificação), [PDL](./src/Monteverso.Ratings/docs/Regras.md#8-cálculo-de-pdl), [MD3](./src/Monteverso.Ratings/docs/Regras.md#11-md3-de-promoção-entre-ligas) e [rebaixamentos](./src/Monteverso.Ratings/docs/Regras.md#12-proteções-e-rebaixamentos).
- [Mediana e reset](./src/Monteverso.Ratings/docs/Regras.md#16-mediana-e-reset-parcial-do-mmr), [inatividade](./src/Monteverso.Ratings/docs/Regras.md#17-reposicionamento-e-inatividade) e [desempates do ranking](./src/Monteverso.Ratings/docs/Regras.md#18-ranking-e-desempates).

## Publicar com um domínio

A imagem Docker, os workflows de CI/CD e os requisitos do proxy Caddy estão em [docs/docker-ci.md](./docs/docker-ci.md).

Para a primeira implantação basta **uma instância de API, arquivos estáticos e SQL Server**. Não é necessário Redis. Faça backup do banco, teste a restauração e persista o diretório de chaves de Data Protection da conta que roda a API (cookies e os códigos de email pendentes dependem dele).

1. O frontend gera os arquivos estáticos em seu próprio repositório. Aqui, gere o backend com `dotnet publish .\src\Monteverso.Api -c Release -o .\publish\api`. Use um serviço para manter a API ativa, como systemd ou um serviço Windows; não use `dotnet run` em produção.
2. Configure `ASPNETCORE_ENVIRONMENT=Production`, `ASPNETCORE_URLS=http://127.0.0.1:5080`, `Site__PublicUrl=https://seu-dominio`, `ReverseProxy__TrustedProxyIp=127.0.0.1` (endereço IPv4 do qual o proxy conecta à API; obrigatório em produção), a conexão SQL e a senha SMTP por configuração protegida do host. Configure também `Storage__AvatarDirectory` para uma pasta gravável e persistente fora da publicação da aplicação; faça backup dos avatares junto com o banco. Use certificado válido com `Encrypt=True;TrustServerCertificate=False` no SQL. Restrinja entrada externa a HTTPS; SQL e Kestrel não precisam ficar expostos à internet.
3. Aplique as migrações **uma vez por versão** com credencial de implantação. Em produção o processo da aplicação não precisa de privilégios para criar ou alterar tabelas. Gere um script revisável com `dotnet ef migrations script --idempotent --project .\src\Monteverso.Api --output .\migration.sql` no ambiente de desenvolvimento configurado.
4. Configure DNS apontando para o servidor e termine TLS no proxy. Exemplo de Caddyfile (troque domínio e caminho):

   ```caddyfile
   jogos.exemplo.com {
       header Referrer-Policy no-referrer
       @backend path /api/* /hub/*
       handle @backend {
           reverse_proxy 127.0.0.1:5080
       }
       handle {
           root * /srv/monteverso/site
           try_files {path} /index.html
           file_server
       }
   }
   ```

   O proxy preserva o caminho e suporta WebSocket; o fallback da SPA permite abrir salas e partidas pelo link direto. Se o proxy tiver limite de corpo, permita pelo menos 16 MB para `POST /api/accounts/banner` e 11 MB para `POST /api/accounts/avatar` (tamanho do arquivo mais a margem do multipart). Não registre query strings de confirmação/recuperação nem códigos de sala nos logs de acesso. Em produção a API só aceita `X-Forwarded-For`/`X-Forwarded-Proto` do endereço em `ReverseProxy__TrustedProxyIp` e não inicia sem ele; com o Caddy em container, use o IP estático do container (veja [Proxy confiável](./docs/docker-ci.md#proxy-confiável)).
5. Valide o domínio, certificado, envio/entrega SMTP, uma confirmação, uma recuperação e uma partida em dois navegadores antes de abrir ao público. Monitore falhas de email: a fila de envio é limitada e em memória; após falha ou reinício, o usuário pode pedir reenvio. Mais de uma instância exigiria distribuição das notificações SignalR e chaves compartilhadas.

## Build e testes

O build da solução não precisa de banco configurado, SMTP nem frontend:

```powershell
dotnet build .\Monteverso.slnx -c Release
dotnet test .\tests\Monteverso.GameRules.Tests -c Release
```

O segundo comando executa os testes de regras em memória de Damas e Dixit com xUnit; não requer SQL Server.

Para rodar, **sem SQL Server**, as regras de rating (inclusive as simulações reproduzíveis com 2, 3 e 8 participantes) e os testes de arquitetura:

```powershell
dotnet test .\tests\Monteverso.IntegrationTests -c Release --filter "FullyQualifiedName~RatingTests|FullyQualifiedName~ArchitectureTests"
```

Os [testes de arquitetura](./tests/Monteverso.IntegrationTests/ArchitectureTests.cs) garantem que os jogos dependem só do contrato, que o contrato depende só do runtime, que só o `Program.cs` nomeia um jogo concreto e que o catálogo recusa definições inválidas. Também cobrem o pareamento da fila para mesas de qualquer tamanho.

O comando completo abaixo também verifica HTTP, SignalR, ordenação, fila, salas, prazos, virada de temporada, concorrência e reversão de uma falha de gravação. Ele hospeda ainda um jogo de teste de 3 a 5 jogadores ([BidsGame](./tests/Monteverso.IntegrationTests/BidsGame.cs), em `MultiSeatGameTests`) para provar que a plataforma funciona sem conhecer as regras, e converte dados do modelo anterior com a migração `MultiplayerGames` (`LegacyMigrationTests`). O cenário de falha adiciona e remove uma restrição somente no catálogo descartável.

O teste SQL/HTTP cria um catálogo aleatório `Monteverso_Test_<guid>` e remove **somente esse catálogo** ao final. A conexão padrão de teste é `.\SQLEXPRESS01` com autenticação integrada; para outro SQL de testes, defina `MONTEVERSO_TEST_SQL` (precisa de permissão de criar e excluir o catálogo temporário). O teste não usa o banco da aplicação nem envia email real; captura códigos e links em memória e avança um relógio simulado para validar expiração, limite de tentativas, intervalo e limite horário de reenvio.

```powershell
dotnet test .\tests\Monteverso.IntegrationTests -c Release
```
