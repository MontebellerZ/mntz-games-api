# Monteverso — plano da primeira versão jogável

Plano original do produto, preservado no repositório da API. Os caminhos da API abaixo são relativos à raiz deste repositório. As entregas identificadas como frontend pertencem ao repositório separado `mntz-games-front`, que mantém seu próprio `docs/plan.md`; não são dependências locais do backend.

## Escopo e critérios de aceite

| Requisito | Entrega observável | Etapa / evidência prevista |
|---|---|---|
| REQ-001 Marca e navegação | Site responsivo em português com identidade do kit, catálogo, perfil e mesa acessíveis pelo menu | P1 / repositório frontend, `src` |
| REQ-002 Contas | Cadastro, confirmação por email, login, saída, recuperação de senha e sessão após recarregar | P2 / `src/Monteverso.Api/Platform/Accounts` |
| REQ-003 Damas | Partida de 64 casas decidida no servidor, incluindo lei da maioria, capturas encadeadas, promoção, vitórias e empates | P3 / `src/Monteverso.Api/Games/Checkers` e testes |
| REQ-004 Pareamento | Fila por ritmo exato; entrar, cancelar e encontrar outro jogador; sem duas partidas simultâneas | P4 / `src/Monteverso.Api/Platform/Lobby` |
| REQ-005 Convites | Link privado compartilhável, com expiração, uso único e retomada após login | P4 / `src/Monteverso.Api/Platform/Lobby` |
| REQ-006 Mesa online | Dois clientes veem a mesma partida, relógios e resultado; desconectar não pausa o tempo; reconectar recupera a posição | P4–P5 / `src/Monteverso.Api/Platform/Matches`, `src/Monteverso.Api/Platform/Realtime`; mesa no frontend |
| REQ-007 Operação | SQL Server, migração inicial, SMTP com STARTTLS, configuração sem credenciais versionadas, instruções para servir em um domínio | P2, P5 / infraestrutura, migrações e documentação |

## Decisões

React, TypeScript e Vite no cliente; monólito modular ASP.NET Core com controllers, EF Core, SQL Server e um hub SignalR autenticado. Uma instância da API inicialmente. A autoridade sobre tempo, identidade, pares e jogadas é do servidor. Regras independentes de transporte e persistência. A plataforma administra partidas; o módulo de damas administra o tabuleiro. Sem guideline de migração aplicável: produto novo sobre um frontend inicial. A arquitetura e os critérios são os acordados na conversa; não há sistema legado a converter.

Filas e convites usam os mesmos oito ritmos: **1+0, 1+1, 3+0, 3+2, 5+0, 5+3, 10+0, 10+5** (minutos iniciais por pessoa e incremento em segundos após o lance). Partidas individuais de Damas, não organização de torneios, emparceiramento suíço ou arbitragem de conduta presencial.

## Etapas e tarefas

1. **P1 — Interface e contratos.**
   - [x] T001 [P] [Plan:1.1] Aplicar tokens, logotipos, tipografia, navegação e formulários a `src/App.tsx` e módulos no repositório do frontend.
2. **P2 — Plataforma e operação.**
   - [x] T002 [P] [Plan:2.1] Implementar contas via Identity, cookie, controllers, tokens por email e configuração segura em `src/Monteverso.Api/Platform/Accounts` e `src/Monteverso.Api/Infrastructure`.
   - [x] T003 [Plan:2.2] Centralizar a configuração SQL Server e gerar migração do esquema em `src/Monteverso.Api/Infrastructure/Persistence`.
3. **P3 — Regras.**
   - [x] T004 [P] [Plan:3.1] Implementar e testar geração de lances e adjudicação conforme as regras brasileiras em `src/Monteverso.Api/Games/Checkers`.
4. **P4 — Partidas.**
   - [x] T005 [Plan:4.1] Persistir filas, convites, participantes e transições concorrentes em `src/Monteverso.Api/Platform/Lobby`.
   - [x] T006 [Plan:4.2] Implementar relógios, lances, encerramento, histórico e notificações em `src/Monteverso.Api/Platform/Matches` e `src/Monteverso.Api/Platform/Realtime`.
   - [x] T007 [Plan:4.3] Integrar lobby, convites e tabuleiro com seleção de trajetórias completas em `src/games/checkers`, no repositório do frontend.
5. **P5 — Verificação e publicação.**
   - [x] T008 [Plan:5.1] Executar build, testes de regras e fluxos com dois jogadores; documentar configuração, publicação e limites das verificações em `README.md`.

Validar sem usar caixas postais reais nem modificar bancos com dados de terceiros. Distinguir simulação local, verificação de integração e verificação de produção.

## Limites dos repositórios

Cada repositório mantém ferramentas, configurações, testes, documentação e scripts próprios. Na API, a solução está na raiz, os fontes em `src/Monteverso.Api` e os projetos de teste em `tests`. O frontend mantém seu `package.json`, lockfile, `src`, `tests` e `docs`. Nenhuma execução de build ou teste depende de arquivos da pasta externa que contém os dois clones. Integrações entre aplicações usam apenas HTTP/WebSocket.
