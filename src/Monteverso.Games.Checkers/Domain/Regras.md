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

**Verificação independente** (na raiz do repositório da API, SDK .NET 10): `dotnet test .\tests\Monteverso.GameRules.Tests -c Release`. Os testes de Damas e Dixit ficam no mesmo projeto xUnit; não iniciam a API nem exigem SQL Server.

## Competição online

As regras abaixo pertencem à **integração de Damas** ([CheckersGame](../CheckersGame.cs)), fora do motor de lances. Prazos, presença, desistência, empate por acordo e revanche são da plataforma e valem para todos os jogos; Damas usa os valores padrão de `GameInfo` (tolerância de 60 s e carência de 5 s) e habilita o empate por acordo. Para o cálculo de MMR, PDL, séries, ranking e temporadas, consulte o [regulamento geral de rating](../../Monteverso.Ratings/docs/Regras.md).

### Ritmos e categorias de rating

Cada ritmo é um modo do jogo (`GameMode`), com id estável como `3+0`, `5+3` ou `sem-limite`. Em `M+I`, cada lado começa com `M` minutos e recebe `I` segundos após concluir uma jogada. Para classificar o ritmo, [CheckersGame.Category](../CheckersGame.cs) estima a duração **por jogador** com 40 incrementos, seguindo o [critério de categorias de tempo do Chess.com](https://support.chess.com/en/articles/8705367-why-are-there-different-ratings-in-live-chess):

```text
Tempo estimado em segundos = minutos iniciais × 60 + incremento em segundos × 40
```

Os 40 incrementos são uma estimativa para escolher a categoria, não um limite de lances. A duração real da partida nunca troca o rating utilizado.

| Categoria | Critério | Ritmos disponíveis e tempo estimado |
|---|---|---|
| Bullet | Com relógio, menos de 180 s | Nenhum ritmo disponível atualmente. |
| Blitz | De 180 s inclusive a menos de 600 s | 3+0 (180 s), 3+2 (260 s), 5+0 (300 s), 5+3 (420 s) |
| Rápidas | A partir de 600 s inclusive | 10+0 (600 s), 10+5 (800 s) |
| Clássicas | Sem relógio | Sem limite (`sem-limite`) |

O caso sem relógio é identificado antes de comparar as faixas: **Sem limite não é Bullet**. Há um rating por categoria, não por combinação de minutos e incremento. Por exemplo, quatro partidas em 3+0 e uma em 5+3 completam a mesma MD5 de Blitz. A primeira partida em 10+0 inicia outra MD5, a de Rápidas.

A fila pública, porém, requer o **mesmo ritmo exato**. Duas pessoas em 3+0 e 5+3 compartilham a classificação Blitz, mas não são pareadas entre si nessas filas. Entre os candidatos compatíveis, o lobby aplica o [pareamento por MMR](../../Monteverso.Ratings/docs/Regras.md#6-pareamento-por-mmr).

### Resultado e abandono

A partida guarda a categoria do ritmo no momento da criação, e a [pontuação da plataforma](../../Monteverso.Api/Platform/Ratings/MatchRatings.cs) usa essa categoria, independentemente da cor do jogador. O assento 0 joga de brancas e o 1 de pretas. Vitória e derrota correspondem ao primeiro e segundo lugares. No empate, ambos ficam em primeiro com resultado de empate. Fila, sala por link ou pública e revanche valem igualmente quando há temporada ativa.

| Encerramento | Tratamento competitivo |
|---|---|
| Vitória pelas regras do tabuleiro, rendição ou tempo esgotado | Uma vitória e uma derrota comum, sem multa. |
| Empate automático ou por acordo | Empate para os dois participantes. |
| Abandono por desconexão | Vitória comum para o adversário e derrota com multa somente para quem abandonou. |

- Com relógio, há **5 segundos de carência** antes de começar a contagem do primeiro lance das brancas. A regra também vale em revanche. Sem limite não há carência de relógio.
- A tolerância por desconexão é de **60 segundos na vez do jogador**. A contagem parte do mais recente entre o início da vez e a desconexão. Se caiu enquanto o outro jogava, esse intervalo anterior não é descontado da tolerância da sua vez.
- Reconectar antes do prazo permite continuar, desde que o relógio não tenha acabado. Com 59,999 segundos de ausência na vez, ainda há tempo; ao completar 60 segundos, o prazo venceu. Uma reconexão tardia não anula um prazo vencido só porque o servidor ainda não o processou.
- Vale o primeiro prazo a vencer. Se o relógio acabar **antes ou exatamente junto** com a tolerância, a derrota é por tempo, sem multa de abandono. Se a tolerância expirar primeiro, é abandono. A regra de abandono também vale em **Sem limite**, mesmo que a mesa não volte a ser aberta.
- Confirmar a desistência é rendição. Apenas fechar a aba não equivale a render-se nem pausa a partida.
- Uma revanche pedida pelos dois jogadores dentro da janela de **10 minutos** cria outra partida, com cores invertidas. O resultado anterior não é substituído.

Referências: [definição de Damas](../CheckersGame.cs), [prazos](../../Monteverso.Api/Platform/Matches/MatchRules.cs), [regras da mesa](../../Monteverso.Api/Platform/Matches/Application/MatchTable.cs), [resolução da partida](../../Monteverso.Api/Platform/Matches/Application/MatchService.cs) e [testes de prazo e virada](../../../tests/Monteverso.IntegrationTests/RatingDeadlineTests.cs).
