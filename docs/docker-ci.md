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
| `ReverseProxy__TrustedProxyIp` | **Obrigatória em `Production`.** Endereço IPv4 do container do Caddy, único remetente aceito para `X-Forwarded-For`/`X-Forwarded-Proto`. Na infraestrutura atual: `172.18.0.3`. Veja [Proxy confiável](#proxy-confiável). |
| `Email__Host`, `Email__Port`, `Email__UseSsl`, `Email__UserName`, `Email__Password`, `Email__FromAddress`, `Email__SenderName` | SMTP. Validados na inicialização. |
| `Storage__AvatarDirectory` | Opcional. Padrão: `/app/App_Data/avatars`. |

### Dados persistentes

| Caminho no container | Conteúdo |
| --- | --- |
| `/app/App_Data/avatars` | Fotos e banners dos perfis (os metadados ficam no SQL Server). |
| `/home/app/.aspnet/DataProtection-Keys` | Chaves de Data Protection. Sem persistência, toda recriação do container invalida as sessões e os códigos de email pendentes. |

Os dois diretórios já existem na imagem com dono `$APP_UID`; volumes nomeados herdam essa permissão. Faça backup deles junto com o banco. As chaves ficam sem criptografia em repouso: restrinja o acesso ao volume.

## Integração com o Caddy

O Caddy roda em um container na rede Docker `homelab`. Ao conectar a API a essa rede:

- Encaminhe `/api/*` e `/hub/*` para a API **sem remover o prefixo**; o restante vai para o container do frontend. O `reverse_proxy` do Caddy já suporta WebSocket (SignalR em `/hub/game`).
- Normalize `X-Forwarded-For` nos dois `reverse_proxy` da API (veja [IP do visitante](#ip-do-visitante-cloudflare-tunnel-caddy-e-api)).
- Permita corpo de requisição de pelo menos 16 MB para `POST /api/accounts/banner` e 11 MB para `POST /api/accounts/avatar`.
- Não registre query strings nos logs de acesso (links de confirmação e recuperação carregam tokens).

### Cabeçalho `X-Monteverso`

A API responde `403` a todo `POST`, `PUT` e `DELETE` em `/api` sem `X-Monteverso: 1` (`Program.cs`). É a proteção contra CSRF: um formulário de outro site não consegue definir cabeçalhos personalizados. O frontend já envia `X-Monteverso: 1` em toda requisição que não é `GET` (`src/platform/api.ts`).

Portanto o Caddy precisa **repassar** o cabeçalho `X-Monteverso` recebido do navegador até a API, sem removê-lo. Ele **não deve adicionar nem sobrescrever** esse cabeçalho (por exemplo com `header_up X-Monteverso 1`): isso faria toda requisição encaminhada passar pela verificação e anularia a proteção. O comportamento padrão do `reverse_proxy` já preserva os cabeçalhos do cliente.

### Proxy confiável

`UseForwardedHeaders` (primeiro middleware de `Program.cs`) processa somente `X-Forwarded-For` e `X-Forwarded-Proto`, com `ForwardLimit = 1`. `X-Forwarded-Host` e `X-Forwarded-Prefix` são ignorados. Não use `ASPNETCORE_FORWARDEDHEADERS_ENABLED`: ele passaria a confiar em qualquer remetente.

Em `Production` a API exige `ReverseProxy__TrustedProxyIp`: um único endereço IPv4 (sem máscara, lista ou espaços). Se estiver ausente ou inválido, a API não inicia e informa o nome da configuração, sem repetir o valor recebido. Os padrões do ASP.NET Core (loopback `127.0.0.0/8` e `::1`) são removidos e apenas esse endereço é confiável. Na infraestrutura atual o Caddy está na rede Docker `homelab` com o endereço `172.18.0.3`:

```text
ReverseProxy__TrustedProxyIp=172.18.0.3
```

O valor não é secreto; é configuração de implantação, como `Site__PublicUrl`.

Por que só o IP do Caddy:

- O limite de requisições de `/api/accounts` (30 por minuto) é agrupado pelo IP do cliente resolvido a partir de `X-Forwarded-For`. Qualquer remetente confiável pode escolher esse IP.
- Confiar na rede inteira (`172.18.0.0/16`) permitiria que outro container da mesma rede forjasse o IP de clientes e o esquema `https`. Requisições de qualquer outro endereço seguem sendo atendidas, mas seus cabeçalhos encaminhados são ignorados: a API usa o IP real da conexão e o esquema `http`.
- Com `ForwardLimit = 1` só a última entrada de `X-Forwarded-For` é usada; entradas anteriores a ela são descartadas. Por isso o Caddy precisa entregar um `X-Forwarded-For` com um único valor, o IP do visitante (veja [IP do visitante](#ip-do-visitante-cloudflare-tunnel-caddy-e-api)).

A comparação aceita também a forma IPv4 mapeada em IPv6 (`::ffff:172.18.0.3`), que o Kestrel reporta quando escuta em socket dual-stack.

O endereço precisa ser **estático**: no Compose do Caddy, fixe `ipv4_address: 172.18.0.3` na rede `homelab` (a sub-rede da rede deve contê-lo e ele não pode estar em uso por outro container). Sem isso o Docker pode atribuir outro IP ao Caddy depois de uma recriação, os cabeçalhos passam a ser ignorados (todos os clientes compartilham o limite do IP do Caddy), e o endereço antigo pode ser reaproveitado por outro container, que passaria a ser confiável. A API não precisa de IP fixo e não deve publicar a porta `8080` no host.

Fora de `Production` (`Development` e os testes automatizados) a variável não é exigida nem lida, e vale o padrão do ASP.NET Core: apenas loopback é confiável. Esta configuração não altera cookies (sempre `Secure` em produção), a verificação de `Origin` do SignalR (compara com `Site__PublicUrl`) nem o cabeçalho `X-Monteverso`.

### IP do visitante: Cloudflare Tunnel, Caddy e API

O caminho de uma requisição é:

```text
visitante -> Cloudflare -> Tunnel (conecta ao Caddy a partir de 172.18.0.1) -> Caddy (172.18.0.3) -> API
```

Cada salto confia somente no anterior:

| Salto | Confia em | Lê o IP do visitante de |
| --- | --- | --- |
| Caddy | `172.18.0.1/32` (Tunnel) | `CF-Connecting-IP` |
| API | `172.18.0.3/32` (Caddy), `ForwardLimit = 1` | `X-Forwarded-For` normalizado pelo Caddy |

A API **não muda** com esta seção: continua confiando apenas em `ReverseProxy__TrustedProxyIp=172.18.0.3` e usando `ForwardLimit = 1`. Não confie no Tunnel (`172.18.0.1`) nem em Cloudflare na API, e não aumente `ForwardLimit`.

#### Por que normalizar `X-Forwarded-For`

Quando a requisição vem de um proxy confiável, o `reverse_proxy` do Caddy preserva o `X-Forwarded-For` recebido e acrescenta à direita o endereço da conexão anterior. Sem normalização, a API receberia algo como:

```text
X-Forwarded-For: <valores repassados pelo Tunnel>, 172.18.0.1
```

- Com `ForwardLimit = 1` a API usaria `172.18.0.1`: todos os visitantes compartilhariam o mesmo limite de `/api/accounts` (30 por minuto), e qualquer um poderia bloquear o login dos demais.
- Aumentar `ForwardLimit` também não resolve: as entradas à esquerda podem incluir o que o próprio navegador enviou em `X-Forwarded-For`, que Cloudflare repassa acrescentando o IP real à direita. O visitante poderia escolher o próprio IP e escapar do limite.

Por isso o Caddy determina o IP do visitante uma única vez, a partir de `CF-Connecting-IP`, e substitui o cabeçalho inteiro por esse valor antes de encaminhar à API.

#### Configuração do Caddy

Opções globais do servidor ([documentação](https://caddyserver.com/docs/caddyfile/options#trusted-proxies)):

- `trusted_proxies static 172.18.0.1/32`: só requisições vindas do Tunnel têm cabeçalhos de IP considerados. As demais usam o endereço da conexão.
- `trusted_proxies_strict`: lê os cabeçalhos da direita para a esquerda e para no primeiro endereço não confiável, em vez de aceitar o primeiro valor à esquerda, que o cliente pode forjar.
- `client_ip_headers CF-Connecting-IP`: o IP do visitante vem de `CF-Connecting-IP` (o padrão seria `X-Forwarded-For`).

O resultado fica no placeholder `{client_ip}`. Em cada `reverse_proxy` da API, `header_up X-Forwarded-For {client_ip}` sobrescreve o cabeçalho com esse único valor ([documentação](https://caddyserver.com/docs/caddyfile/directives/reverse_proxy#headers)). Aplique-o **tanto em `/api` quanto em `/hub`**; o frontend não precisa dele.

Exemplo (domínio, nomes dos containers e a forma como o Tunnel se conecta ao Caddy são ilustrativos; ajuste ao ambiente):

```caddyfile
{
	servers {
		trusted_proxies static 172.18.0.1/32
		trusted_proxies_strict
		client_ip_headers CF-Connecting-IP
	}
}

jogos.exemplo.com {
	@api path /api /api/*
	handle @api {
		reverse_proxy monteverso-api:8080 {
			header_up X-Forwarded-For {client_ip}
		}
	}
	@hub path /hub /hub/*
	handle @hub {
		reverse_proxy monteverso-api:8080 {
			header_up X-Forwarded-For {client_ip}
		}
	}
	handle {
		reverse_proxy monteverso-front:80
	}
}
```

Não remova nem sobrescreva `X-Monteverso` e `Origin`: eles continuam sendo repassados do navegador (veja [Cabeçalho `X-Monteverso`](#cabeçalho-x-monteverso)).

#### Quando `CF-Connecting-IP` é confiável

`CF-Connecting-IP` é um cabeçalho comum: qualquer cliente que alcance o Caddy por outro caminho pode enviá-lo com um valor arbitrário. Ele só tem valor quando a conexão vem do Tunnel. O Caddy garante isso porque só lê `client_ip_headers` em requisições de `trusted_proxies`; nas demais, `{client_ip}` é o endereço real da conexão e o cabeçalho é ignorado.

Essa garantia depende de `172.18.0.1` representar **somente** o Tunnel:

- `172.18.0.1` é o gateway da rede `homelab`, e conexões originadas no próprio host chegam com esse endereço. Isso inclui tráfego encaminhado por portas que o Caddy publique no host (`ports:` no Compose), conforme o modo de publicação do Docker. Não exponha as portas do Caddy à internet nem à rede local; a entrada pública deve ser apenas o Tunnel.
- Não confie em faixas maiores (`private_ranges`, `172.18.0.0/16`) no Caddy: outros containers da rede poderiam forjar `CF-Connecting-IP`.
- Se o Tunnel passar a rodar em container na rede `homelab`, troque `172.18.0.1/32` pelo IP fixo desse container.

## Migrações

O container **não** aplica migrações. Aplique-as uma vez por versão, com backup e credencial de implantação, seguindo a seção "Publicar com um domínio" do [README](../README.md) (`dotnet ef migrations script --idempotent ...`). Nenhum workflow executa migrações em bancos reais.

## CI (`.github/workflows/ci.yml`)

Executa em Pull Requests para `dev` ou `prd`, com permissão `contents: read`, e nunca publica imagens. Durante a renomeação, também aceita os nomes antigos `DEV` e `PRD`:

1. `dotnet build Monteverso.slnx -c Release`;
2. `dotnet test tests/Monteverso.GameRules.Tests` (regras de Damas e Dixit, sem banco);
3. `dotnet test tests/Monteverso.IntegrationTests` com um SQL Server 2025 descartável;
4. build da imagem Docker sem push.

O SQL Server de teste (`mcr.microsoft.com/mssql/server:2025-latest`, edição Developer) roda somente dentro do runner do GitHub, publicado apenas em `127.0.0.1`. A senha de `sa` é gerada a cada execução e mascarada nos logs. Os testes recebem a conexão por `MONTEVERSO_TEST_SQL` (`tests/Monteverso.IntegrationTests/OnlineGameTests.cs`), criam catálogos `Monteverso_Test_<guid>` e os removem ao final. `TrustServerCertificate=True` vale apenas para esse container efêmero com certificado autoassinado.

## CD (`.github/workflows/cd.yml`)

Executa em `push` na `prd` (ou na antiga `PRD`, durante a renomeação) e publica `ghcr.io/montebellerz/mntz-games-api` usando o `GITHUB_TOKEN` com `packages: write`. Não há deploy, SSH nem secrets de produção.

Tags:

- `sha-<commit>`: commit completo de origem;
- `prd-build-<run_number>-<run_attempt>`: número da execução do workflow.

Labels OCI: `org.opencontainers.image.source` (repositório) e `org.opencontainers.image.revision` (commit).

Para que só código validado seja publicado, o Ruleset da `prd` deve exigir o check de CI. Essa configuração é feita no GitHub, fora deste repositório. Após a renomeação e a validação dos workflows, remova os nomes antigos dos filtros de ambos os projetos.
