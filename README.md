# Monteverso · API

Backend do Monteverso: ASP.NET Core com controllers, SignalR, Identity e EF Core para SQL Server. A primeira mesa é de Damas para dois jogadores, com fila pública por relógio ou convite privado. Consulte o [plano](./docs/plan.md) e as [evidências da implementação](./docs/batch-report.yaml).

## Organização do repositório

```text
mntz-games-api/
├── Monteverso.slnx
├── .config/dotnet-tools.json
├── src/Monteverso.Api/
│   ├── Monteverso.Api.csproj
│   ├── Program.cs
│   ├── appsettings.json
│   ├── appsettings.Development.json   (local, fora do Git)
│   ├── Platform/
│   ├── Games/
│   └── Infrastructure/
├── src/Monteverso.Ratings/
│   └── docs/Regras.md
├── tests/
│   ├── Monteverso.Checkers.Tests/
│   └── Monteverso.IntegrationTests/
├── docs/
└── README.md
```

Este é um repositório independente do frontend. **Todos os comandos abaixo partem desta pasta**. A solução, os projetos de teste e as ferramentas não dependem de arquivos da pasta pai nem da localização do repositório do frontend.

Mantenha código executável em `src`, testes em `tests` e documentação em `docs`. Dentro da API, preserve a divisão por módulo em `Platform` e `Games`, os controllers HTTP e a infraestrutura compartilhada. Não coloque projetos de teste dentro do projeto web: isso faria o SDK incluir seus fontes no build da aplicação. Os testes de integração resolvem o conteúdo da API pelo `ProjectReference` e pelo manifesto do `WebApplicationFactory`, sem subir diretórios do workspace manualmente. Novos jogos devem seguir a mesma separação; não são aplicações ou repositórios independentes.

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

## Jogar

- Crie uma conta, confirme o email e entre. Para experimentar entre amigos, use duas contas em perfis de navegador diferentes.
- A confirmação de conta, a recuperação de senha e a troca de email enviam um email com um **código de 6 dígitos** e um botão; o endereço do link não aparece por extenso. O link do botão leva só um token aleatório (sem o email); a API guarda apenas o hash SHA-256 dele e encontra a conta por esse hash. Código e botão valem **15 minutos** e só funcionam uma vez, e cada novo email invalida o anterior. Após **5 códigos errados** é preciso pedir outro (o botão também deixa de valer). Repetir o clique em um link de confirmação já usado continua respondendo como confirmado, o que evita erro em cliques duplos e em leitores de link dos provedores. Um novo envio exige **60 segundos** de intervalo, com no máximo **5 emails por hora** por conta e finalidade.
- Na edição do perfil (`/profile/edit`), o jogador pode trocar ou remover a **foto** e o **banner**. A foto aceita PNG/JPEG de até 10 MB e 4096 × 4096 pixels, e é reduzida proporcionalmente para no máximo 1024 × 1024 pixels e menos de 2 MB. O banner aceita PNG/JPEG de até 15 MB, 5120 pixels por lado e 16 megapixels; o servidor faz um recorte 3:1 de até 1536 × 512 pixels e menos de 1,5 MB. Ambos são salvos em WebP sem guardar o original; avatares antigos continuam funcionando. Os arquivos ficam em `Storage:AvatarDirectory` (por padrão, `App_Data/avatars` sob o diretório de conteúdo da API). As URLs em `/api/avatars/` e `/api/banners/` têm cache imutável e mudam a cada substituição.
- Os uploads podem incluir os três campos multipart `cropX`, `cropY` (posição normalizada de 0 a 1000) e `cropZoom` (1000 a 3000, representando 1× a 3×). A foto é recortada em 1:1 e o banner em 3:1 antes da compressão, levando em conta a orientação da imagem; sem os campos, mantém-se o comportamento anterior.
- O **nome de jogador** é **único sem diferenciar maiúsculas de minúsculas** (coluna com collation `Latin1_General_100_CI_AS_SC` e índice único): `Ana`, `ANA` e ` ana ` são o mesmo nome. A API normaliza espaços, aceita até 80 caracteres e recusa caracteres de controle e de formatação invisíveis. `POST /api/accounts/name` responde `409` para nome em uso (o próprio nome, só com outra caixa, é permitido), e o cadastro (`/register`) aplica a mesma regra com um `409` que **não depende do email**, para não revelar quais emails existem. O nome é lido ao vivo em convites, mesas e histórico, então a troca aparece em todo lugar.
- **Perfil público**: `GET /api/players/{id}` devolve só `id`, `name`, `avatarUrl` e `bannerUrl` (nunca o email). `GET /api/players/{id}/history` devolve `{ items, hasNext }` com até 10 partidas encerradas por página, da mais recente à mais antiga. Aceita `page` (começa em 1), `game` (por exemplo, `Damas`), `search` (trecho do nome do adversário) e `againstMe=true` (somente confrontos com o usuário da sessão). Ambos exigem sessão e respondem `404` para id desconhecido. O histórico próprio de `/api/matches/history` continua retornando as últimas 50 partidas.
- `GET /api/matches/{id}` permite a outros usuários autenticados ver partidas encerradas, com `side: null` e sem ações de jogador. Partidas em andamento e comandos continuam restritos aos participantes. A visão inclui `whiteId` e `blackId` para ligar os nomes aos perfis.
- Os dois endpoints de histórico incluem `gameName` em cada partida. Hoje todas as partidas armazenadas são de Damas; ao adicionar um jogo, a API deve informar o nome correspondente a cada partida.
- Troca de senha (`POST /api/accounts/password`): requer sessão e senha atual, conta erros para o bloqueio de tentativas, aplica a mesma política de senha do cadastro e recusa uma nova senha igual à atual. Após a troca, códigos pendentes são invalidados, a sessão atual continua ativa e as demais são encerradas na próxima revalidação do carimbo de segurança (aproximadamente 30 minutos).
- Troca de email (`POST /api/accounts/email`, exige sessão e a **senha atual**; erro de senha conta para o bloqueio de tentativas): envia o código de 6 dígitos e o botão ao **novo** endereço e responde `202`. Depois que a senha é validada, um endereço que já pertence a outra conta recebe `409` ("Esse email já está vinculado a outra conta.") e nada é enviado; isso revela a existência do email apenas para quem está logado e informou a senha correta. O email só muda em `POST /api/accounts/email/confirm`, com o `code` (exige a sessão do próprio jogador) ou o `token` do botão (funciona em outro navegador ou aparelho e repetir o clique continua respondendo sucesso). Valem as mesmas regras de 15 minutos, uso único, 5 tentativas, 60 s de intervalo e 5 envios por hora. O endereço é verificado de novo na confirmação (`409` se alguém o usou antes), o login passa a ser o novo email, os links de recuperação de senha pendentes são invalidados e o carimbo de segurança muda, o que encerra as outras sessões em até ~30 minutos.
- No lobby escolha **3+0, 3+2, 5+0, 5+3, 10+0, 10+5 ou Sem limite**. Em `3+2`, cada jogador começa com três minutos e ganha dois segundos ao concluir uma jogada. `Sem limite` não usa relógio nem prazo de partida; a desconexão ainda pode encerrar a partida por abandono. Apenas ritmos idênticos formam pares. A fila prioriza o MMR mais próximo na categoria, usando a ordem de chegada para desempate; as cores são sorteadas.
- O lobby retorna `lastRhythm`, o ritmo da partida mais recente da conta (em andamento ou encerrada), inclusive `sem-limite`. Entrar na fila ou criar um convite sem iniciar uma partida não muda esse valor; contas sem partidas recebem `null`.
- Em vez de entrar na fila, você pode criar um convite e compartilhar o link. Vale por 24 horas, para um adversário, e pode ser cancelado. Antes de aceitar, o convidado vê quem convidou, o ritmo e a validade via `GET /api/lobby/invites/{code}` (exige login; responde `410` se o convite não existir mais). O código não aparece na tela. Aceitar um convite sai da espera anterior. Só pode haver uma partida em andamento por jogador.
- Selecione a peça e os pousos em sequência. O servidor só aceita uma trajetória legal completa da posição atual. Desistência, empate por acordo, tempo e abandono são resolvidos no servidor. Fechar a aba não pausa a partida. Ao voltar, o cliente consulta o estado oficial.
- Partidas com relógio (inclusive a revanche) começam com **5 segundos de carência**: o relógio das brancas só passa a descontar depois disso (`graceMs` na resposta), para compensar quem demora a carregar a mesa. Em `Sem limite`, não há relógio ou prazo para fazer lances.
- Presença: o jogador está **online** enquanto tem a conexão SignalR aberta ou leu a partida nos últimos 10 segundos (`whiteOnline`/`blackOnline`). Fechar a conexão o marca offline na hora; uma queda de rede é percebida pelo SignalR em até ~30 segundos. Na vez de um jogador offline, ele perde por **abandono** se continuar desconectado por **60 segundos** (contados do início da vez ou da desconexão, o que vier depois), salvo se o relógio acabar antes; `abandonMs` informa o prazo e a partida termina com o motivo `Abandono por desconexão`. A presença fica em memória, o que exige uma única instância da API.
- Empate: quem recebe a proposta pode aceitar (`POST /api/matches/{id}/draw`) ou recusar (`POST /api/matches/{id}/draw/decline`). Depois de uma recusa, quem propôs só pode propor de novo após o próximo lance (`drawDeclinedBy`).
- Revanche: até **10 minutos** após o fim, `POST /api/matches/{id}/rematch` pede a revanche; o mesmo pedido feito pelo adversário aceita e cria a nova partida com as cores invertidas (`rematchId`), desde que quem pediu ainda esteja online e nenhum dos dois esteja em outra partida. `POST /api/matches/{id}/rematch/decline` recusa. `canRematch` indica se ainda cabe pedir. Carência, abandono e prazo de revanche ficam em `Platform/Matches/MatchRules.cs`.
- Cada partida guarda o histórico de lances (`moves`, com a trajetória e se houve captura). Partidas iniciadas antes da migração `MatchMoves` começam com histórico vazio. Encerrada a partida, a resposta inclui `score`: o placar acumulado das partidas finalizadas entre os dois jogadores, em qualquer cor (vitória vale 1 e empate 0,5 para cada um). Recusa de empate e revanche usam colunas da migração `MatchPresenceRematch`. A migração `AccountProfileChanges` adiciona o destino do desafio de troca de email e o índice único do nome de jogador; se já existirem nomes repetidos (ignorando maiúsculas), ela os renomeia antes de criar o índice: mantém o nome da conta com email confirmado (ou, no empate, de menor `Id`) e acrescenta um espaço e os 8 primeiros caracteres do `Id` às demais (`ANA` → `ANA 5f152842`), com `-2`, `-3`… se esse nome já existir, de modo que a renomeação nunca colide com outra conta nem com outro nome gerado, e respeitando o limite de 80. O `Down` não restaura os nomes antigos. Faça backup antes de aplicá-la e reinicie a API depois.
- A fila pública precisa de presença renovada: a reserva expira após 90 segundos sem renovação. As partidas e os convites existentes sobrevivem ao reinício da API.
- O [perfil de regras](./src/Monteverso.Api/Games/Checkers/Domain/Regras.md) identifica o regulamento brasileiro utilizado, como são contadas repetições e finais empatados, e quais procedimentos presenciais não se aplicam a uma partida online.

## Rating e temporadas

Consulte o **[regulamento geral de rating](./src/Monteverso.Ratings/docs/Regras.md)** para as fórmulas, exemplos e casos de fronteira. Os [ritmos, categorias e critérios de abandono de Damas](./src/Monteverso.Api/Games/Checkers/Domain/Regras.md#competição-online) pertencem à integração do jogo.

Aplique as migrações até `RatingCentersAndStandings` antes de iniciar a nova versão da API. **Nenhuma temporada é iniciada pela migração.** Antes da primeira, a fila usa ordem de chegada e as partidas não valem pontos. Fila, convite e revanche contam na temporada vigente no instante de encerramento, inclusive quando o servidor processa um prazo vencido depois da virada. A migração não recalcula MMR, PDL ou resultados anteriores. Ela recupera a data de desempate de Damas quando há histórico completo desde a quinta partida. Registros antigos sem data verificável ficam antes dos novos e empatam por identificador até a próxima mudança visível.

### Integração de um jogo

O [motor de rating](./src/Monteverso.Ratings/RatingEngine.cs) é uma biblioteca .NET sem dependências da API, de jogos ou de banco. O jogo fornece a mesa completa e recebe um `RatingChange` por id. Não calcule uma vez por adversário: todos os participantes usam os valores **anteriores** à partida.

1. A integração escolhe a categoria. Um jogo com rating único usa uma chave estável (por exemplo, `Única`) mesmo que ofereça vários relógios. O motor não conhece jogos, relógios ou categorias.
2. Sob o bloqueio da partida, selecione a temporada pelo instante de encerramento. Use [RatingHistory.Load](./src/Monteverso.Api/Platform/Ratings/RatingHistory.cs) dentro da transação, tanto na fila quanto no resultado. Ele recupera a experiência do mesmo jogador, jogo e categoria, cria o estado inicial ou aplica `anterior.NextSeason(centros)` com um centro por virada, em ordem cronológica. Não cria classificações para temporadas puladas.
3. Informe em cada `Participant` o estado, `RatingGames` (total de partidas anteriores **desse rating**, somando as temporadas até a atual), a colocação (1 é a melhor, com empates permitidos), o resultado de PDL (`Win`, `Draw` ou `Loss`) e se houve abandono. `RatingState.Games` conta apenas a temporada atual. No 1x1 resultado e posição devem concordar. No multiplayer, pessoas na mesma colocação podem ter resultados de PDL diferentes; o abandono exige derrota e última colocação.
4. Chame `RatingEngine.Calculate(participantes)` uma vez. Grave o novo `State` privado com `PlayerRating.Apply(estado, instanteDeEncerramento)` junto com o resultado, na mesma transação. `PdlChange` é a variação para exibição, não uma instrução para somar pontos. Nunca serialize `State` para o cliente.

[Damas](./src/Monteverso.Api/Games/Checkers/CheckersRatings.cs) traduz as cores e o resultado, aplica as alterações às entidades e guarda somente o resumo público de cada lado na partida. A leitura histórica usa esse resumo, nunca o rating atual. O lobby escolhe adversários; o motor não acessa a fila.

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

Saia e entre novamente para renovar o papel `Admin` no cookie do Identity. Em **Ranking → Configurações da temporada**, clique em **Iniciar temporada**. A data final é opcional e pode ser definida ou alterada enquanto a temporada estiver aberta. O último dia é inclusivo (Brasília). A API já grava o início da sucessora à meia-noite do dia seguinte; não depende de um processo agendado. Veja [exemplos HTTP](./ratings.http).

### Regras de classificação

- [Independência dos ratings](./src/Monteverso.Ratings/docs/Regras.md#1-independência-dos-ratings), [MMR e fator K](./src/Monteverso.Ratings/docs/Regras.md#4-mmr-e-fator-k) e [pareamento](./src/Monteverso.Ratings/docs/Regras.md#6-pareamento-por-mmr).
- [MD5](./src/Monteverso.Ratings/docs/Regras.md#7-md5-e-primeira-classificação), [PDL](./src/Monteverso.Ratings/docs/Regras.md#8-cálculo-de-pdl), [MD3](./src/Monteverso.Ratings/docs/Regras.md#11-md3-de-promoção-entre-ligas) e [rebaixamentos](./src/Monteverso.Ratings/docs/Regras.md#12-proteções-e-rebaixamentos).
- [Mediana e reset](./src/Monteverso.Ratings/docs/Regras.md#16-mediana-e-reset-parcial-do-mmr), [inatividade](./src/Monteverso.Ratings/docs/Regras.md#17-reposicionamento-e-inatividade) e [desempates do ranking](./src/Monteverso.Ratings/docs/Regras.md#18-ranking-e-desempates).

## Publicar com um domínio

Para a primeira implantação basta **uma instância de API, arquivos estáticos e SQL Server**. Não é necessário Redis. Faça backup do banco, teste a restauração e persista o diretório de chaves de Data Protection da conta que roda a API (cookies e os códigos de email pendentes dependem dele).

1. O frontend gera os arquivos estáticos em seu próprio repositório. Aqui, gere o backend com `dotnet publish .\src\Monteverso.Api -c Release -o .\publish\api`. Use um serviço para manter a API ativa, como systemd ou um serviço Windows; não use `dotnet run` em produção.
2. Configure `ASPNETCORE_ENVIRONMENT=Production`, `ASPNETCORE_URLS=http://127.0.0.1:5080`, `Site__PublicUrl=https://seu-dominio`, a conexão SQL e a senha SMTP por configuração protegida do host. Configure também `Storage__AvatarDirectory` para uma pasta gravável e persistente fora da publicação da aplicação; faça backup dos avatares junto com o banco. Use certificado válido com `Encrypt=True;TrustServerCertificate=False` no SQL. Restrinja entrada externa a HTTPS; SQL e Kestrel não precisam ficar expostos à internet.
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

   O proxy preserva o caminho e suporta WebSocket; o fallback da SPA permite abrir convites e partidas pelo link direto. Se o proxy tiver limite de corpo, permita pelo menos 16 MB para `POST /api/accounts/banner` e 11 MB para `POST /api/accounts/avatar` (tamanho do arquivo mais a margem do multipart). Não registre query strings de confirmação/recuperação nem códigos de convite nos logs de acesso. Se o proxy não rodar em loopback, configure explicitamente seu IP confiável na API.
5. Valide o domínio, certificado, envio/entrega SMTP, uma confirmação, uma recuperação e uma partida em dois navegadores antes de abrir ao público. Monitore falhas de email: a fila de envio é limitada e em memória; após falha ou reinício, o usuário pode pedir reenvio. Mais de uma instância exigiria distribuição das notificações SignalR e chaves compartilhadas.

## Build e testes

O build da solução não precisa de banco configurado, SMTP nem frontend:

```powershell
dotnet build .\Monteverso.slnx -c Release
dotnet run --project .\tests\Monteverso.Checkers.Tests -c Release
```

O segundo comando executa os testes de domínio de damas (um executável de testes, não um projeto VSTest).

Para rodar as regras de rating **sem SQL Server**, inclusive as simulações reproduzíveis com 2, 3 e 8 participantes:

```powershell
dotnet test .\tests\Monteverso.IntegrationTests -c Release --filter "FullyQualifiedName~RatingTests"
```

O comando completo abaixo também verifica HTTP, SignalR, ordenação, fila, prazos, virada de temporada, concorrência e reversão de uma falha de gravação. O cenário de falha adiciona e remove uma restrição somente no catálogo descartável.

O teste SQL/HTTP cria um catálogo aleatório `Monteverso_Test_<guid>` e remove **somente esse catálogo** ao final. A conexão padrão de teste é `.\SQLEXPRESS01` com autenticação integrada; para outro SQL de testes, defina `MONTEVERSO_TEST_SQL` (precisa de permissão de criar e excluir o catálogo temporário). O teste não usa o banco da aplicação nem envia email real; captura códigos e links em memória e avança um relógio simulado para validar expiração, limite de tentativas, intervalo e limite horário de reenvio.

```powershell
dotnet test .\tests\Monteverso.IntegrationTests -c Release
```
