# Docker, CI e CD

Este documento descreve a imagem da API, os workflows do GitHub Actions e o que ainda precisa ser definido para a implantação com Docker e Caddy. O frontend tem sua própria imagem (Nginx) no repositório `mntz-games-front`.

## Imagem

O [Dockerfile](../Dockerfile) compila `src/Monteverso.Api` com o SDK do .NET 10 e executa o resultado na imagem `mcr.microsoft.com/dotnet/aspnet:10.0`, como usuário sem privilégios (`$APP_UID`).

- Porta interna: `8080` (`ASPNETCORE_HTTP_PORTS`). TLS termina no Caddy; a porta não deve ser publicada na internet.
- `ASPNETCORE_ENVIRONMENT` não é definido na imagem, então vale `Production` (cookie sempre `Secure`, `Site:PublicUrl` obrigatoriamente HTTPS).
- `appsettings.Development.json` e qualquer `appsettings.*.json` ficam fora da imagem (`.dockerignore` e `CopyToPublishDirectory="Never"`). O `appsettings.json` versionado contém apenas labels `{{...}}`; a API recusa iniciar enquanto houver labels em `ConnectionStrings` ou `Email`.

### Configuração em tempo de execução

Forneça por variáveis de ambiente (nunca no repositório nem na imagem):

| Variável | Uso |
| --- | --- |
| `ConnectionStrings__DefaultConnection` | SQL Server da aplicação (com senha; use `Encrypt=True;TrustServerCertificate=False` com certificado válido). |
| `Site__PublicUrl` | Origem pública HTTPS, por exemplo `https://jogos.exemplo.com`. Usada nos links de email e na verificação de `Origin` do SignalR em `/hub`. |
| `Email__Host`, `Email__Port`, `Email__UseSsl`, `Email__UserName`, `Email__Password`, `Email__FromAddress`, `Email__SenderName` | SMTP. Validados na inicialização. |
| `Storage__AvatarDirectory` | Opcional. Padrão: `/app/App_Data/avatars`. |

### Dados persistentes

| Caminho no container | Conteúdo |
| --- | --- |
| `/app/App_Data/avatars` | Fotos e banners dos perfis (os metadados ficam no SQL Server). |
| `/home/app/.aspnet/DataProtection-Keys` | Chaves de Data Protection. Sem persistência, toda recriação do container invalida as sessões e os códigos de email pendentes. |

Os dois diretórios já existem na imagem com dono `$APP_UID`; volumes nomeados herdam essa permissão. Faça backup deles junto com o banco. As chaves ficam sem criptografia em repouso: restrinja o acesso ao volume.

## Integração com o Caddy (pendente)

A rede Docker e o Caddy ainda não existem. Quando forem criados:

- Encaminhe `/api/*` e `/hub/*` para a API **sem remover o prefixo**; o restante vai para o container do frontend. O `reverse_proxy` do Caddy já suporta WebSocket (SignalR em `/hub/game`).
- Permita corpo de requisição de pelo menos 16 MB para `POST /api/accounts/banner` e 11 MB para `POST /api/accounts/avatar`.
- Não registre query strings nos logs de acesso (links de confirmação e recuperação carregam tokens).

### Cabeçalho `X-Monteverso`

A API responde `403` a todo `POST`, `PUT` e `DELETE` em `/api` sem `X-Monteverso: 1` (`Program.cs`). É a proteção contra CSRF: um formulário de outro site não consegue definir cabeçalhos personalizados. O frontend já envia `X-Monteverso: 1` em toda requisição que não é `GET` (`src/platform/api.ts`).

Portanto o Caddy precisa **repassar** o cabeçalho `X-Monteverso` recebido do navegador até a API, sem removê-lo. Ele **não deve adicionar nem sobrescrever** esse cabeçalho (por exemplo com `header_up X-Monteverso 1`): isso faria toda requisição encaminhada passar pela verificação e anularia a proteção. O comportamento padrão do `reverse_proxy` já preserva os cabeçalhos do cliente.

### Proxy confiável (pendente)

`UseForwardedHeaders` usa os padrões do ASP.NET Core, que só aceitam `X-Forwarded-For`/`X-Forwarded-Proto` vindos de loopback. Com o Caddy em outro container, esses cabeçalhos serão ignorados até que o endereço (ou a rede) do Caddy seja configurado como confiável na API. Até lá, o limite de requisições de `/api/accounts` agrupa todos os clientes pelo IP do Caddy. Essa configuração será feita quando a rede Docker for definida; `Program.cs` não foi alterado nesta etapa.

## Migrações

O container **não** aplica migrações. Aplique-as uma vez por versão, com backup e credencial de implantação, seguindo a seção "Publicar com um domínio" do [README](../README.md) (`dotnet ef migrations script --idempotent ...`). Nenhum workflow executa migrações em bancos reais.

## CI (`.github/workflows/ci.yml`)

Executa em Pull Requests para `DEV` ou `PRD`, com permissão `contents: read`, e nunca publica imagens:

1. `dotnet build Monteverso.slnx -c Release`;
2. `dotnet test tests/Monteverso.GameRules.Tests` (regras de Damas e Dixit, sem banco);
3. `dotnet test tests/Monteverso.IntegrationTests` com um SQL Server 2025 descartável;
4. build da imagem Docker sem push.

O SQL Server de teste (`mcr.microsoft.com/mssql/server:2025-latest`, edição Developer) roda somente dentro do runner do GitHub, publicado apenas em `127.0.0.1`. A senha de `sa` é gerada a cada execução e mascarada nos logs. Os testes recebem a conexão por `MONTEVERSO_TEST_SQL` (`tests/Monteverso.IntegrationTests/OnlineGameTests.cs`), criam catálogos `Monteverso_Test_<guid>` e os removem ao final. `TrustServerCertificate=True` vale apenas para esse container efêmero com certificado autoassinado.

## CD (`.github/workflows/cd.yml`)

Executa somente em `push` na `PRD` (merge de PR aprovado) e publica `ghcr.io/montebellerz/mntz-games-api` usando o `GITHUB_TOKEN` com `packages: write`. Não há deploy, SSH nem secrets de produção.

Tags:

- `sha-<commit>`: commit completo de origem;
- `prd-build-<run_number>-<run_attempt>`: número da execução do workflow.

Labels OCI: `org.opencontainers.image.source` (repositório) e `org.opencontainers.image.revision` (commit).

Para que só código validado seja publicado, o Ruleset da `PRD` deve exigir o check de CI. Essa configuração é feita no GitHub, fora deste repositório.
