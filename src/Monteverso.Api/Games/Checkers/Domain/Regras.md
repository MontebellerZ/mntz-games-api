# Damas

**Perfil adotado:** variante brasileira de 64 casas, conforme a [Confederação Brasileira de Damas, Regras de Jogo, Anexo I](https://www.passeidireto.com/arquivo/118695811/cbjd-regras-damas-010113) (edição identificada como 01/01/2013), pp. 3–6. O [CODEX nacional, arts. 95 e 97–100](https://damasciencias.com.br/regras-competicao.html) corrobora os critérios de vitória, repetição e finais. As regras de captura brasileiras também aparecem nas [regras da IDF, arts. 4.1–4.11 e 4.16](https://idf64.org/rules-of-the-game/). Não misturamos os prazos de empate da IDF ou do [CODEX paulista de 2020, art. 59](https://damasciencias.com.br/codex/) com os do anexo nacional.

## Lance e vitória

`Board[0]` é a8; `Board[63]` é h1. As brancas começam embaixo e jogam primeiro. O caminho contém a origem e **cada pouso**, não as casas atravessadas nem as peças tomadas. Pedras andam uma casa para a frente; damas percorrem diagonais livres. Ambas capturam para os dois lados. Uma dama pode pousar em qualquer casa livre depois do adversário, desde que complete uma cadeia de comprimento máximo.

A maioria é calculada entre **todas** as peças e trajetórias do jogador. Em empate de quantidade não há preferência por dama. Numa cadeia, as peças tomadas ainda obstruem a diagonal; casas vazias, inclusive a origem, podem ser visitadas novamente. A coroação só acontece se a pedra **terminar** o lance na última fileira. Quem perde todas as peças ou fica sem lance na sua vez perde a partida.

## Empate automático

| Situação | Prazo |
|---|---|
| Mesmo tabuleiro (incluindo coroas) e mesmo jogador na vez | Terceira ocorrência, mesmo intercalada |
| Apenas damas se moveram, sem captura | 20 lances **de cada lado** (40 meias-jogadas) |
| D×D, 2D×D, D+P×D, 2D×2D, 2D×(D+P) | 5 lances de cada lado |
| 3D, 2D+P ou D+2P contra D que domina a grande diagonal a1–h8 | 5 lances de cada lado |

D = dama; P = pedra. Cores intercambiáveis. A contagem começa **depois** do lance que estabelece o final. Captura, movimento de pedra ou coroação não reiniciam os cinco lances entre dois finais previstos. Se a posição deixa de se enquadrar, a contagem especial não se aplica. Para o art. 100, “domínio” significa que a dama solitária é a única ocupante de a1–h8. Uma vitória concretizada no último lance tem precedência.

`CheckersState` preserva os dois contadores e as posições anteriores reversíveis em JSON. Depois de uma captura ou lance de pedra não é possível repetir o tabuleiro anterior; descartar esse trecho do histórico é seguro. Persista **o estado inteiro**: importar apenas o tabuleiro e a vez inicia as contagens do zero. O servidor recebe apenas um caminho do cliente e aplica-o ao estado confiável.

**Limites:** as reivindicações de empate com planilha e árbitro são substituídas pela contagem automática. O módulo não julga conduta, quedas de seta, abandono ou empate por acordo, nem implementa finais de outros regulamentos ou análise teórica de posições.

**Verificação independente** (na raiz do repositório da API, SDK .NET 10): `dotnet run --project .\tests\Monteverso.Checkers.Tests\Checkers.Tests.csproj -c Release`. É um executável sem NuGet externo, banco, API ou navegador.
