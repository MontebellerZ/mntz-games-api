# Monteverso — regulamento do sistema de rating

O sistema responde a três perguntas diferentes:

| Pergunta                           | Informação usada                                                                          |
| ---------------------------------- | ------------------------------------------------------------------------------------------- |
| Contra quem devo jogar?            | **MMR** (*Matchmaking Rating*), a estimativa privada de habilidade.                 |
| Quanto avancei ou recuei?          | **Elo visível**: liga, divisão, Pontos de Liga (**PDL**) ou placar da série. |
| Quem está à frente na temporada? | **Ranking**: ordem da classificação visível, com desempates próprios.             |

Ganhar 15 de MMR não implica ganhar 15 PDL. Dois jogadores com a mesma patente podem ter adversários e ganhos diferentes. E dois jogadores com o mesmo MMR podem estar em posições bem diferentes no ranking.

Este documento descreve o **motor de cálculo** e os serviços de **histórico, pareamento, temporadas e ranking** que o utilizam. A integração de cada jogo define quais mesas são compatíveis, qual rating usar, como determinar os resultados e quando declarar abandono. Essas decisões pertencem ao regulamento de cada jogo.

## Guia de leitura

| Assunto                    | Seções                                                                                                                                                                                                                                                                 |
| -------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| Fundamentos                | [1. Independência](#1-independência-dos-ratings) · [2. Partidas válidas](#2-quando-uma-partida-conta) · [3. Escala](#3-ligas-divisões-e-escala-numérica)                                                                                                             |
| Habilidade                 | [4. MMR e K](#4-mmr-e-fator-k) · [5. Mesas com vários participantes](#5-mesas-com-vários-participantes) · [6. Pareamento](#6-pareamento-por-mmr)                                                                                                                        |
| Classificação            | [7. MD5](#7-md5-e-primeira-classificação) · [8. Cálculo de PDL](#8-cálculo-de-pdl) · [9. Empates](#9-empates)                                                                                                                                                         |
| Progressão                | [10. Promoção](#10-promoção-entre-divisões) · [11. MD3](#11-md3-de-promoção-entre-ligas) · [12. Proteções e quedas](#12-proteções-e-rebaixamentos) · [13. Campeão](#13-liga-campeão)                                                                         |
| Resultados e temporadas    | [14. Abandono](#14-derrota-comum-e-abandono) · [15. Virada](#15-temporadas-e-instante-de-encerramento) · [16. Mediana e reset](#16-mediana-e-reset-parcial-do-mmr) · [17. Reposicionamento](#17-reposicionamento-e-inatividade)                                           |
| Consulta e implementação | [18. Ranking](#18-ranking-e-desempates) · [19. Exibição](#19-o-que-o-jogador-vê) · [20. Exemplo completo](#20-uma-partida-completa-dos-dois-lados) · [21. Integração](#21-contrato-de-integração) · [22. Verificação](#22-referências-e-casos-de-verificação) |

## 1. Independência dos ratings

Um **rating** é a trajetória de **um jogador em um jogo e uma categoria**. Cada temporada guarda seu próprio registro dessa trajetória.

```text
Trajetória do jogador  = jogador + jogo + categoria
Registro da temporada  = jogador + jogo + categoria + temporada
Grupo do ranking       =           jogo + categoria + temporada
Grupo da mediana       =           jogo + categoria + temporada encerrada
```

Um jogo pode ter apenas uma categoria estável, chamada, por exemplo, `Única`. Outro pode agrupar várias modalidades em `A` e outras em `B`. Só a chave de categoria escolhida pela integração determina se há compartilhamento. Uma opção diferente na criação da mesa **não cria, por si só, outro rating**.

### Dois contadores, duas finalidades

| Contador antes da partida | O que soma                                                                        | Quando reinicia         | Para que serve                                              |
| ------------------------- | --------------------------------------------------------------------------------- | ----------------------- | ----------------------------------------------------------- |
| `RatingGames`           | Partidas anteriores desse jogador, jogo e categoria, até a temporada em questão | Não reinicia na virada | Identificar as primeiras 20 partidas da trajetória.        |
| `RatingState.Games`     | Partidas anteriores desse rating na temporada atual                               | A cada temporada        | Identificar a MD5 e determinar se já há patente pública. |

**Exemplo:** a mesma conta está prestes a jogar em quatro contextos. Os números abaixo são anteriores à próxima partida.

| Jogo | Categoria   | Total | Na temporada | Próxima partida                           |
| ---- | ----------- | ----: | -----------: | ------------------------------------------ |
| A    | Principal   |   500 |           32 | Classificado, K = 30.                      |
| A    | Alternativa |    12 |            7 | Classificado, K = 120, sem teto de 35 PDL. |
| B    | Principal   |   500 |            2 | Terceira da MD5, K = 120, sem PDL.         |
| C    | Única      |     0 |            0 | Estreia com 800 MMR, primeira da MD5.      |

O nome `Principal` em dois jogos não os une. Jogar na primeira linha não conclui a MD5 da terceira, não consome a calibração da segunda e não interrompe a inatividade da quarta.

Também são independentes a patente, o MMR, os PDL, as proteções, o placar e o acumulado da MD3, a vantagem de nova tentativa e a data de desempate. A temporada segue um calendário comum, mas **não existe um Elo único da conta**.

## 2. Quando uma partida conta

1. A plataforma usa o **instante oficial de encerramento** para determinar a temporada. Antes da primeira temporada não há pontuação nem consumo das 20 partidas.
2. Durante uma temporada, as partidas competitivas encerradas contam igualmente, sejam de fila pública, sala ou revanche. Repetir o adversário não reduz o peso do resultado. Entrar na fila, entrar em uma sala ou iniciar uma partida não conta.
3. O jogo fornece o resultado final de cada participante. Vitória, empate, derrota e derrota por abandono contam **uma partida por participante**, inclusive durante séries.
4. O sistema lê os estados anteriores de todos, calcula a mesa uma única vez e grava os novos estados junto com o resultado. Consultar novamente uma partida encerrada não pontua de novo.

### Ordem de cálculo para cada participante

```text
Estado anterior, já ajustado para a temporada da partida
  → escolher K pelo histórico e pela situação ANTES da partida
  → calcular o novo MMR, incluindo eventual multa
  → incrementar o contador da temporada uma vez
  → se estava em MD5:
       partidas 1 a 4: continuar sem patente
       partida 5: atribuir a patente pelo NOVO MMR e iniciar com 10 PDL
    senão:
       calcular a variação de PDL pelos valores ANTERIORES
       resolver MD3, promoção, trava em zero, proteção ou queda
  → produzir o estado final e a variação que pode ser exibida
```

O estado anterior de um adversário nunca é substituído pelo resultado que ele acabou de receber durante o cálculo da mesma mesa. Isso importa especialmente quando os participantes têm fatores K diferentes.

## 3. Ligas, divisões e escala numérica

A **patente** é a combinação de liga e divisão. As divisões sobem de **1 para 2 para 3**. `Tier` é o índice numérico da patente, não a posição do jogador no ranking. Vai de 0 a 21.

Cada célula indica **`Tier` · faixa de equivalência** para um saldo visível normal.

| Liga     | Índice da liga | Divisão 1                                 | Divisão 2       | Divisão 3       |
| -------- | --------------: | ------------------------------------------ | ---------------- | ---------------- |
| Madeira  |               0 | 0 · 0–99                                 | 1 · 100–199    | 2 · 200–299    |
| Ferro    |               1 | 3 · 300–399                              | 4 · 400–499    | 5 · 500–599    |
| Bronze   |               2 | 6 · 600–699                              | 7 · 700–799    | 8 · 800–899    |
| Prata    |               3 | 9 · 900–999                              | 10 · 1000–1099 | 11 · 1100–1199 |
| Ouro     |               4 | 12 · 1200–1299                           | 13 · 1300–1399 | 14 · 1400–1499 |
| Platina  |               5 | 15 · 1500–1599                           | 16 · 1600–1699 | 17 · 1700–1799 |
| Diamante |               6 | 18 · 1800–1899                           | 19 · 1900–1999 | 20 · 2000–2099 |
| Campeão |               7 | **21 · 2100 ou mais, sem divisão** | —               | —               |

```text
Tier = 3 × índice da liga + (divisão − 1)       para Madeira a Diamante
Tier = 21                                        para Campeão
Equivalência (Evis) = 100 × Tier + saldo de pontos
```

| Situação                    | Cálculo        |                Equivalência |
| ----------------------------- | --------------- | ---------------------------: |
| Madeira 1, 0 PDL              | 0 × 100 + 0    |                            0 |
| Bronze 3, 10 PDL              | 8 × 100 + 10   |                          810 |
| Ouro 2, 81 PDL                | 13 × 100 + 81  |                         1381 |
| Diamante 3, 99 PDL            | 20 × 100 + 99  |                         2099 |
| Campeão, 347 PDL             | 21 × 100 + 347 |                         2447 |
| Prata 3 em MD3, acumulado 109 | 11 × 100 + 109 | 1209, apenas para o cálculo |

Da Madeira ao Diamante, o saldo público vai de **0 a 99**. Chegar a 100 resolve imediatamente uma promoção ou abre a MD3. Na MD3, a equivalência usa o **acumulado oculto**, que pode sair da faixa da tabela. No último exemplo, 1209 não torna o jogador Ouro 1: ainda é necessário vencer a série.

Durante a MD5 não há equivalência usada para calcular PDL. O valor interno inicial `Tier = 0` não significa que o jogador já foi classificado em Madeira 1.

## 4. MMR e fator K

O MMR começa em **800** na estreia daquele rating. É um número de ponto flutuante, não um saldo inteiro de PDL. Não há piso de zero nem teto de Diamante ou Campeão para o MMR. As aproximações neste documento servem apenas para leitura; o cálculo seguinte usa o valor sem arredondamento de apresentação.

### 4.1. Qual K vale nesta partida?

O sistema usa Elo dinâmico por pares. **K** multiplica a diferença entre o resultado obtido e o esperado. É escolhido individualmente, antes de incrementar os contadores:

```text
Se Games < 5 OU RatingGames < 20: K = 120
Caso contrário:                   K = 30
```

| Total anterior | Jogos anteriores na temporada | Partida que será disputada        |   K | PDL dessa partida                        |
| -------------: | ----------------------------: | ---------------------------------- | --: | ---------------------------------------- |
|              0 |                             0 | 1ª da carreira                    | 120 | Nenhum.                                  |
|              4 |                             4 | 5ª da carreira                    | 120 | Atribui 10; não calcula ganho ou perda. |
|              5 |                             5 | 6ª da carreira                    | 120 | Sem teto de 35.                          |
|             19 |                            19 | 20ª da carreira                   | 120 | Sem teto de 35.                          |
|             20 |                            20 | 21ª da carreira                   |  30 | Teto de 35 antes de multa.               |
|             20 |                             2 | 21ª da carreira, 3ª da temporada | 120 | Nenhum: está em MD5.                    |
|            102 |                             4 | 5ª da temporada                   | 120 | Atribui 10.                              |
|            103 |                             5 | 6ª da temporada                   |  30 | Teto de 35 antes de multa.               |

As duas condições não se somam. Uma estreia não recebe K = 240. As cinco classificatórias **fazem parte** das primeiras 20, não são cinco partidas extras. Uma MD3, por si só, não acelera o MMR.

**Exemplo entre temporadas:** com 14 partidas na temporada anterior, as cinco da nova MD5 levam o total a 19. A sexta da nova temporada ainda tem K = 120; a sétima tem K = 30. Com 15 partidas anteriores, a sexta já tem K = 30.

### 4.2. Probabilidade e resultado

Para o participante `i` contra cada outro participante `j`:

```text
Eij = 1 / (1 + 10 ^ ((MMRj − MMRi) / 400))

Sij = 1     se i ficou à frente de j
      0,5   se os dois empataram na colocação
      0     se i ficou atrás de j

ΔMMR = Ki × média de (Sij − Eij) para todos os j diferentes de i
MMR final = MMRi + ΔMMR − (15 se houve abandono de i; senão 0)
```

Em um duelo há apenas uma comparação. A expectativa é 0,5 para habilidades iguais. Uma vitória improvável rende mais; uma derrota esperada custa menos. **Patente, PDL, proteções e placar da MD3 não entram nessa conta.**

### 4.3. Quanto muda em um duelo?

Diferença = MMR do adversário menos o seu. Uma diferença positiva indica um adversário mais forte. Valores aproximados, antes de qualquer multa.

| Diferença | Expectativa própria | K = 30: vitória |  Empate | Derrota | K = 120: vitória |  Empate |  Derrota |
| ---------: | -------------------: | ---------------: | ------: | ------: | ----------------: | ------: | -------: |
|      −400 |               90,91% |            +2,73 | −12,27 | −27,27 |            +10,91 | −49,09 | −109,09 |
|      −200 |               75,97% |            +7,21 |  −7,79 | −22,79 |            +28,83 | −31,17 |  −91,17 |
|      −100 |               64,01% |           +10,80 |  −4,20 | −19,20 |            +43,19 | −16,81 |  −76,81 |
|          0 |               50,00% |              +15 |       0 |    −15 |               +60 |       0 |     −60 |
|       +100 |               35,99% |           +19,20 |   +4,20 | −10,80 |            +76,81 |  +16,81 |  −43,19 |
|       +200 |               24,03% |           +22,79 |   +7,79 |  −7,21 |            +91,17 |  +31,17 |  −28,83 |
|       +400 |                9,09% |           +27,27 |  +12,27 |  −2,73 |           +109,09 |  +49,09 |  −10,91 |

Por exemplo, com 1000 contra 1400, a expectativa é `1 / (1 + 10) = 1/11`. Uma vitória com K = 30 acrescenta `30 × 10/11 ≈ 27,27`. Os valores de 15 e 60 são a variação contra um igual, **não** uma média garantida de todas as partidas.

### 4.4. Fatores diferentes na mesma mesa

Dois jogadores têm 1000 MMR. Um ainda está em calibração; o outro já passou dela.

| Resultado        | Em calibração, K = 120 | Experiente, K = 30 | Mudança na soma |
| ---------------- | -----------------------: | -----------------: | ---------------: |
| Vence o primeiro |                     1060 |                985 |              +45 |
| Empate           |                     1000 |               1000 |                0 |
| Vence o segundo  |                      940 |               1015 |             −45 |

Os pontos não são transferidos diretamente de uma conta para outra. Com o mesmo K para toda a mesa, as variações por pares se compensam, salvo precisão numérica e multas. Com fatores diferentes, a soma pode subir ou cair.

## 5. Mesas com vários participantes

Cada participante é comparado **uma vez** com cada um dos outros. Para uma mesa com `N` pessoas, são `N − 1` comparações por pessoa. A média evita multiplicar a escala de K pelo tamanho da mesa.

O motor recebe dois dados diferentes:

- **`Place`** é a colocação usada pelo MMR. `1` é a melhor; valores iguais indicam empate entre aqueles participantes.
- **`Outcome`** é o resultado usado para os PDL e o placar de MD3: `Win`, `Draw` ou `Loss`. Em um duelo precisa concordar com a colocação. A partir de três participantes, a integração define essa correspondência.

### Exemplo: quatro jogadores, empate na segunda posição

Todos têm 1000 MMR, K = 30, Prata 1 com 50 PDL (`Evis = 950`) e estão fora de série. A integração informa os resultados da coluna `Outcome`. O último abandonou.

| Participante | `Place` | Resultados contra os outros | Média obtida | `Outcome`         | MMR final | PDL finais |
| ------------ | --------: | --------------------------- | ------------: | ------------------- | --------: | ---------: |
| A            |         1 | 1, 1, 1                     |             1 | `Win`             |      1015 |         72 |
| B            |         2 | 0, ½, 1                    |            ½ | `Win`             |      1000 |         72 |
| C            |         2 | 0, ½, 1                    |            ½ | `Loss`            |      1000 |         32 |
| D            |         4 | 0, 0, 0                     |             0 | `Loss` + abandono |       970 |         22 |

Cada comparação tem expectativa ½. B e C empatam no cálculo de MMR, mas recebem PDL diferentes. Para todos, o ajuste de PDL é `(1000 − 950) / 25 = 2`: vitória +22, derrota −18. D perde mais 10 PDL e 15 MMR por abandono. A multa não é dividida entre os demais.

**Outro caso:** em um empate geral entre 600, 1000 e 1400 MMR, o primeiro é comparado com 1000 e 1400, não com a média geral da mesa. Para o MMR, calcula-se a expectativa contra cada pessoa. Para os PDL, usa-se a média dos **outros**: 1200, 1000 e 800, respectivamente. Os empates valem +15, 0 e −15 PDL antes de aplicar a progressão.

O contrato opera por participante. Não há um cálculo separado de força de equipe nem exclusão automática de companheiros das comparações.

## 6. Pareamento por MMR

A fila é responsabilidade do lobby. O motor de rating não cria mesas. A integração primeiro identifica os candidatos compatíveis, excluindo o próprio jogador, quem já aguarda a confirmação de outra mesa e reservas vencidas. Salas, públicas ou por link, não passam pela fila.

- **Antes da primeira temporada:** entre os candidatos compatíveis, vale a ordem de chegada.
- **Com temporada ativa:** o lobby consulta o MMR daquele rating, incluindo os resets pendentes. A estreia usa 800. Uma MD5 incompleta não impede o pareamento.
- A patente, os PDL, a posição no ranking, a MD3 e o valor de K não decidem o adversário.

### Janela de busca da fila atual

Para cada par, `t` é o tempo de espera em segundos de **quem entrou primeiro entre os dois**. A diferença é o valor absoluto da diferença de MMR.

```text
Se t < 90: elegível quando diferença ≤ 100 + 5 × t
Se t ≥ 90: sem limite de diferença de MMR
```

| Espera do mais antigo | Diferença máxima |
| --------------------: | -----------------: |
|                   0 s |                100 |
|                   4 s |                120 |
|                  10 s |                150 |
|                  30 s |                250 |
|                  60 s |                400 |
|                  89 s |                545 |
|                  90 s |         Sem limite |

A fila escolhe **a menor diferença entre os elegíveis**. Em igualdade, prefere o candidato que chegou antes; se os instantes coincidirem, usa o identificador. Não confundir com a data de desempate do ranking.

**Exemplo:** para 1000 MMR, os candidatos 940 e 1070 já cabem na janela inicial. O de 940 fica a 60 pontos e é preferido, mesmo que o de 1070 espere há mais tempo. Se o segundo tivesse 1060, a diferença seria a mesma e venceria a ordem de chegada.

**Exemplo de estreia:** dois jogadores de 800 terminam um duelo com 860 e 740. A distância de 120 não cabe na janela inicial de uma nova busca, mas cabe a partir de 4 segundos de espera do mais antigo. É necessário que a fila seja reavaliada; não há promessa de pareamento no segundo exato.

A reserva expira após 90 segundos **sem renovação**. Renovar uma reserva ainda válida mantém a hora original de entrada. Isso permite alcançar a janela sem limite sem perder a vaga. Esperar ou renovar não altera MMR nem conta uma partida.

## 7. MD5 e primeira classificação

**MD5 significa cinco partidas classificatórias**, não uma disputa encerrada ao obter três vitórias. Cada rating tem a sua em toda temporada. Cinco empates, cinco derrotas ou três vitórias seguidas não alteram a quantidade necessária.

| Momento                        | O que acontece                                                                                                                |
| ------------------------------ | ----------------------------------------------------------------------------------------------------------------------------- |
| Antes da primeira              | Progresso 0/5. Nenhuma patente pública.                                                                                      |
| Após a primeira até a quarta | Atualiza o MMR com K = 120 e mostra 1/5 a 4/5. Não há PDL acumulados, proteção ou posição no ranking.                   |
| Ao término da quinta          | Atualiza o MMR primeiro, calcula a patente, concede **10 PDL** e as proteções do destino. O jogador entra no ranking. |
| A partir da sexta da temporada | O PDL passa a variar. K e teto dependem do total de partidas da trajetória.                                                  |

Sem patente anterior:

```text
Tier inicial = limitar(piso(MMR após a quinta / 100), 0, 18)
```

`piso` arredonda para o inteiro imediatamente inferior ou igual. `limitar(x, a, b)` mantém `x` entre `a` e `b`, inclusive. Com patente anterior, aplicam-se também os [limites de reposicionamento](#17-reposicionamento-e-inatividade).

### Uma estreia da primeira à sexta partida

Os adversários desta sequência têm os MMRs indicados no início de cada duelo. Não há abandono. O jogador ainda não tinha histórico.

| Partida | MMR inicial | Adversário | Resultado |   ΔMMR | MMR final | Situação pública ao final   |
| ------: | ----------: | ----------: | --------- | ------: | --------: | ------------------------------ |
|       1 |      800,00 |         800 | Vitória  |  +60,00 |    860,00 | MD5 1/5                        |
|       2 |      860,00 |         900 | Vitória  |  +66,88 |    926,88 | MD5 2/5                        |
|       3 |      926,88 |        1000 | Empate    |  +12,44 |    939,32 | MD5 3/5                        |
|       4 |      939,32 |        1000 | Derrota   | −49,63 |    889,70 | MD5 4/5                        |
|       5 |      889,70 |         950 | Vitória  |  +70,31 |    960,01 | Prata 1, 10 PDL, 3 proteções |
|       6 |      960,01 |        1050 | Vitória  |  +75,20 |   1035,21 | Prata 1, 34 PDL, 3 proteções |

Na quinta, `piso(960,006… / 100) = 9`: Prata 1. Não se usa o MMR de 889,70 anterior à vitória. Os 60,006… pontos acima de 900 **não** viram PDL. A classificação começa sempre com 10.

Na sexta, a equivalência anterior é 910. O ajuste é aproximadamente `(960,006 − 910)/25 + (1050 − 960,006)/40 = 4,25`. A vitória rende 24 PDL. Mesmo com MMR acima de 1000, o jogador não salta automaticamente para Prata 2: depois da MD5 a progressão é por PDL.

### Fronteiras da primeira MD5

| MMR final | Patente    | PDL | Proteções |
| --------: | ---------- | --: | ----------: |
|      −25 | Madeira 1  |  10 |           0 |
|    799,99 | Bronze 2   |  10 |           1 |
|       800 | Bronze 3   |  10 |           1 |
|    899,99 | Bronze 3   |  10 |           1 |
|       900 | Prata 1    |  10 |           3 |
|   1799,99 | Platina 3  |  10 |           1 |
|      1800 | Diamante 1 |  10 |           3 |
|      2350 | Diamante 1 |  10 |           3 |

Na última linha, o MMR continua 2350. **O teto limita a patente atribuída, não a habilidade estimada.**

## 8. Cálculo de PDL

Só se calcula uma variação de PDL se o jogador **já estava classificado antes da partida**. Usam-se o MMR próprio, a equivalência e os MMRs adversários anteriores à partida, mesmo quando há multa.

### 8.1. Convergência e dificuldade

```text
M = MMR próprio
V = 100 × Tier + pontos (acumulado oculto, se estiver na MD3)
O = média aritmética dos MMRs dos outros participantes

Convergência = (M − V) / 25
Dificuldade  = (O − M) / 40
Ajuste       = Convergência + Dificuldade
```

- **MMR acima do Elo:** aumenta o ganho na vitória e reduz a perda na derrota.
- **MMR abaixo do Elo:** reduz o ganho e aumenta a perda.
- **Adversários mais fortes:** aumentam o ganho e reduzem a perda.
- **Adversários mais fracos:** reduzem o ganho e aumentam a perda.

Esses efeitos podem se reforçar ou se compensar. Um desnível de 100 entre MMR e equivalência contribui com 4 pontos de ajuste. Uma diferença de 100 entre o MMR médio adversário e o próprio contribui com 2,5.

### 8.2. Fórmulas, ordem e limites

| Situação antes da partida                        | Vitória e derrota, em magnitude    | Empate              |
| -------------------------------------------------- | ----------------------------------- | ------------------- |
| Ainda em MD5                                       | Sem cálculo de PDL                 | Sem cálculo de PDL |
| Já classificado, menos de 20 jogos na trajetória | Mínimo 5, **sem teto de 35** | De −15 a +15       |
| Já classificado, 20 ou mais jogos na trajetória  | De 5 a 35                           | De −15 a +15       |

```text
Vitória =  limitar(arredondar(20 + Ajuste), 5, teto)
Derrota = −limitar(arredondar(20 − Ajuste), 5, teto)
Empate  =  limitar(arredondar(Dificuldade), −15, 15)

Se a derrota foi por abandono: subtrair mais 10 PDL depois dos limites.
```

Não se arredondam as parcelas separadamente. O arredondamento final é para o inteiro mais próximo, com meios **para longe de zero**: `+2,5 → +3`, `−2,5 → −3`, `+0,5 → +1`, `−0,5 → −1`.

O mínimo de 5 impede uma vitória de virar perda ou uma derrota de virar ganho. Não garante que o saldo público mude em pelo menos 5: a trava em zero, a proteção e as séries interferem na aplicação. Retirar o teto não multiplica a fórmula por K. Se o ajuste for zero, a vitória continua valendo **20 PDL** mesmo com K = 120.

### 8.3. Tabela de resultados possíveis

Cada linha compara três desfechos alternativos da **mesma** partida, sem multa. Os valores são as variações calculadas antes de aplicar as regras de progressão.

|    M |    V |    O | Ajuste | Vitória | Derrota | Empate | Condição             |
| ---: | ---: | ---: | -----: | -------: | ------: | -----: | ---------------------- |
| 1250 | 1250 | 1250 |      0 |      +20 |    −20 |      0 | Equilíbrio            |
| 1250 | 1250 | 1450 |     +5 |      +25 |    −15 |     +5 | Adversário mais forte |
| 1250 | 1250 | 1050 |    −5 |      +15 |    −25 |    −5 | Adversário mais fraco |
| 1600 | 1250 | 1580 |  +13,5 |      +34 |     −7 |    −1 | Elo abaixo do MMR      |
| 1100 | 1450 | 1120 | −13,5 |       +7 |    −34 |     +1 | Elo acima do MMR       |
| 1100 | 1300 | 1500 |     +2 |      +22 |    −18 |    +10 | Efeitos opostos        |
| 2000 | 1000 | 2000 |    +40 |      +35 |     −5 |      0 | Após a calibração   |
| 2000 | 1000 | 2000 |    +40 |      +60 |     −5 |      0 | Durante a calibração |
| 1000 | 2000 | 1000 |   −40 |       +5 |    −35 |      0 | Após a calibração   |
| 1000 | 2000 | 1000 |   −40 |       +5 |    −60 |      0 | Durante a calibração |

**Exemplo detalhado:** Ouro 1 com 50 PDL, MMR 1600 e adversário de 1580. A equivalência é 1250. Convergência `350/25 = 14`; dificuldade `−20/40 = −0,5`; ajuste `13,5`.

- Vitória: `20 + 13,5 = 33,5 → +34`. Termina com 84 PDL.
- Derrota: `20 − 13,5 = 6,5 → −7`. Termina com 43 PDL.
- Empate: `−0,5 → −1`. Termina com 49 PDL.
- Abandono: `−7 − 10 = −17`. Termina com 33 PDL.

## 9. Empates

No MMR, um empate vale 0,5 contra cada adversário de mesma colocação. No PDL, `Draw` considera **somente a dificuldade**. A convergência não concede pontos por empatar com um igual.

| MMR médio adversário menos o próprio | ΔPDL de empate |
| --------------------------------------: | --------------: |
|                                   −800 |            −15 |
|                                   −100 |             −3 |
|                                    −20 |             −1 |
|                                    −19 |               0 |
|                                       0 |               0 |
|                                     +19 |               0 |
|                                     +20 |              +1 |
|                                    +100 |              +3 |
|                            +600 ou mais |             +15 |

Consequências conforme o estado:

| Antes                         | Evento     | Depois                                                    |
| ----------------------------- | ---------- | --------------------------------------------------------- |
| MD5 4/5                       | Empate     | Completa a MD5 usando o MMR atualizado.                   |
| Prata 1, 98 PDL               | Empate +3  | Prata 2, 5 PDL, 1 proteção.                             |
| Prata 3, 99 PDL               | Empate +1  | Abre MD3 com acumulado 100 e placar inicial da tentativa. |
| MD3 1×1, acumulado 104       | Empate −3 | Continua 1×1, acumulado 101.                             |
| Ouro 2, 3 PDL                 | Empate −5 | Ouro 2, 0 PDL, mesmas proteções.                        |
| Ouro 2, 0 PDL, sem proteção | Empate −5 | Permanece em Ouro 2 com 0.                                |

Um empate pode promover ou iniciar uma série, mas **não rebaixa, não consome proteção e não decide a MD3**. Se mudar apenas o MMR ou o saldo oculto, a prioridade cronológica permanece.

## 10. Promoção entre divisões

Nas divisões 1 e 2, ao atingir ou passar de 100, sobe-se imediatamente. Não há série entre divisões. O excedente acompanha o jogador, com mínimo de 5:

```text
Saldo bruto = saldo anterior + variação calculada
Se bruto ≥ 100: pontos na próxima divisão = máximo(5, bruto − 100)
```

| Antes      | Variação | Bruto | Depois                       |
| ---------- | ---------: | ----: | ---------------------------- |
| Ouro 1, 94 |         +5 |    99 | Ouro 1, 99                   |
| Ouro 1, 95 |         +5 |   100 | Ouro 2, 5                    |
| Ouro 1, 95 |         +7 |   102 | Ouro 2, 5                    |
| Ouro 1, 98 |        +13 |   111 | Ouro 2, 11                   |
| Ouro 2, 99 |        +35 |   134 | Ouro 3, 34                   |
| Ouro 3, 92 |        +17 |   109 | Ouro 3 em MD3, acumulado 109 |

A cada entrada em uma patente, as proteções passam a ser as **do destino**. Se ainda houver 100 pontos ou mais, o motor repete a progressão até chegar a um saldo normal, a uma MD3 obrigatória ou a Campeão.

## 11. MD3 de promoção entre ligas

### 11.1. Abertura e placar

Na divisão 3, atingir 100 não promove diretamente. Abre uma **melhor de três resultados decisivos** para a próxima liga.

- A partida que atingiu o limite **não conta** como vitória da série.
- O saldo bruto inteiro passa a ser o acumulado oculto, sem descontar 100 na abertura.
- A primeira tentativa começa em **0×0**. Uma nova tentativa com vantagem começa em **1×0**.
- Cada vitória soma um ao placar de vitórias; cada derrota, inclusive abandono, soma um às derrotas. Empates não movem o placar.
- Todas as partidas continuam atualizando MMR, experiência e acumulado de pontos. O ajuste de cada uma usa o acumulado **anterior** àquela partida.
- Até a decisão, o jogador permanece na divisão 3. Não há rebaixamento por saldo negativo, gasto de proteção nem promoção por saldo alto no meio da série.

Uma MD3 pode durar mais de três partidas reais. Com vantagem, pode terminar na primeira partida decisiva. Não há limite de empates.

### 11.2. Encerramento

| Placar decisivo      | Destino                           | Saldo de destino                                              | Vantagem                             |
| -------------------- | --------------------------------- | ------------------------------------------------------------- | ------------------------------------ |
| Chegou a 2 vitórias | Primeira patente da liga seguinte | `máximo(5, acumulado final − 100)` e processar excedentes | Removida.                            |
| Chegou a 2 derrotas  | Mesma divisão 3                  | `limitar(acumulado final, 60, 90)`                          | Garantida para a próxima tentativa. |

A partida que decide a série **já está incluída** no acumulado final. Falhar na MD3 não é entrar em uma nova patente: as proteções que restavam são preservadas, não renovadas.

### 11.3. Tentativa vencida com empate

Nos exemplos de progressão, as variações são entradas já calculadas pela fórmula de PDL. O acumulado aparece aqui para explicar a conta, não na interface.

| Etapa    | Resultado | ΔPDL | Saldo interno | O que aparece                 |
| -------- | --------- | ----: | ------------: | ----------------------------- |
| Início  | —        |    — |            92 | Prata 3, 92 PDL               |
| Abertura | Vitória  |   +17 |           109 | Prata 3, MD3 0×0             |
| 1        | Vitória  |   +18 |           127 | MD3 1×0                      |
| 2        | Empate    |   −3 |           124 | MD3 1×0                      |
| 3        | Derrota   |  −24 |           100 | MD3 1×1                      |
| 4        | Vitória  |   +16 |           116 | Ouro 1, 16 PDL, 3 proteções |

### 11.4. Tentativa perdida e nova tentativa

Partindo de 100 acumulados, duas derrotas de 25 deixam 50. A série termina em 0×2 e o piso corrige o saldo para **60**. Outros exemplos:

| Acumulado após a segunda derrota | PDL visíveis após falhar |
| --------------------------------: | -------------------------: |
|                              −10 |                         60 |
|                                60 |                         60 |
|                                78 |                         78 |
|                                90 |                         90 |
|                               132 |                         90 |

De volta à divisão 3 com 60, o jogador ganha 25 e depois 20. Chega a 105 e abre outra série em **1×0**. A vitória automática não é uma partida: não aumenta MMR, experiência ou acumulado.

- Se vencer valendo +22, fecha 2×0 com 127 e sobe com 27 PDL.
- Se perder valendo −18, fica em 1×1 com 87. Ainda não falhou. Se vencer a próxima valendo +15, fecha com 102 e sobe com 5 PDL.
- Se perder duas vezes, falha novamente. A próxima tentativa ainda terá **uma** vitória de vantagem, nunca duas.

### 11.5. Quando se perde a vantagem

| Trajeto após falhar em Ouro 3             | Situação ao voltar a disputar a promoção         |
| ------------------------------------------ | ---------------------------------------------------- |
| Continua em Ouro 3 e recupera os pontos    | Abre em 1×0.                                        |
| Cai para Ouro 2 ou Ouro 1 e volta a Ouro 3 | Mantém 1×0: não saiu da liga.                     |
| Cai de Ouro 1 para Prata 3                 | Perde a vantagem da liga anterior.                   |
| Vence a série e entra em Platina          | A vantagem não é transferida para a próxima liga. |
| Inicia uma nova temporada                  | A série e a vantagem não atravessam a virada.      |

### 11.6. Acumulados extremos

Empates sucessivos podem levar o acumulado abaixo de zero ou acima de várias centenas. O **placar**, e não o saldo, decide o sucesso. Exemplos ao vencer a MD3 de Prata 3:

| Acumulado final | Como o excedente é tratado                        | Resultado                                |
| --------------: | -------------------------------------------------- | ---------------------------------------- |
|            −20 | Piso de 5                                          | Ouro 1, 5 PDL, 3 proteções             |
|             104 | Excedente 4, elevado a 5                           | Ouro 1, 5 PDL, 3 proteções             |
|             199 | Excedente 99                                       | Ouro 1, 99 PDL, 3 proteções            |
|             200 | Ouro 1 com 100 → nova promoção                  | Ouro 2, 5 PDL, 1 proteção              |
|             206 | Ouro 1 com 106 → nova promoção                  | Ouro 2, 6 PDL, 1 proteção              |
|             315 | Ouro 1 com 215 → Ouro 2 com 115                   | Ouro 3, 15 PDL, 1 proteção             |
|             410 | Ouro 1 com 310 → Ouro 2 com 210 → Ouro 3 com 110 | Nova MD3, em Ouro 3, 0×0, acumulado 110 |

O excedente pode atravessar divisões, mas **não pula outra MD3 obrigatória**.

## 12. Proteções e rebaixamentos

### 12.1. Quantas proteções são concedidas?

Uma proteção impede uma queda em **uma derrota iniciada com zero PDL**. Não é uma contagem regressiva de partidas.

| Patente de destino                 |           Cargas ao entrar |
| ---------------------------------- | -------------------------: |
| Madeira 1                          | 0: já é o piso absoluto. |
| Divisão 1 de qualquer outra liga  |                          3 |
| Divisão 2 ou 3, inclusive Madeira |                          1 |
| Campeão                           |                          3 |

A mesma tabela vale para MD5, promoção, queda e excedentes de MD3. As cargas **substituem** o saldo anterior. Não se acumulam, não expiram e não são restauradas por ganhar pontos na mesma patente.

Exemplos: Ouro 1 → Ouro 2 concede 1, mesmo que ainda houvesse 3. Ouro 2 → Ouro 1 concede 3, mesmo sendo queda. Ouro 1 → Prata 3 concede 1. Uma queda para Madeira 1 concede 0.

### 12.2. Ordem da decisão fora de série

| Estado no início                         | Evento                                 | Resultado                                                             |
| ----------------------------------------- | -------------------------------------- | --------------------------------------------------------------------- |
| PDL positivos                             | Desconto menor que o saldo             | Subtrai normalmente.                                                  |
| PDL positivos                             | Desconto igual ou maior que o saldo    | Para em 0. Não consome proteção, não rebaixa e não gera dívida. |
| 0 PDL                                     | Empate com variação nula ou negativa | Continua em 0, sem gastar proteção.                                 |
| 0 PDL e proteção disponível            | Derrota                                | Consome exatamente 1 e permanece em 0.                                |
| 0 PDL, sem proteção, acima de Madeira 1 | Derrota                                | Cai exatamente uma patente.                                           |
| Madeira 1, 0 PDL                          | Derrota                                | Permanece no piso. O MMR ainda varia.                                 |

### 12.3. PDL de destino na queda

Se `perda` é a magnitude **total** da derrota que efetivamente provocou a queda, incluindo multa, o novo saldo é:

```text
PDL de destino = limitar(100 − perda, 60, 90)
```

| Perda total | 100 − perda | Saldo atribuído |
| ----------: | -----------: | ---------------: |
|           5 |           95 |               90 |
|           7 |           93 |               90 |
|          10 |           90 |               90 |
|          19 |           81 |               81 |
|          25 |           75 |               75 |
|          35 |           65 |               65 |
|          40 |           60 |               60 |
|          45 |           55 |               60 |
|          70 |           30 |               60 |

**Não existe saldo fixo de 75.** Não se soma o que faltou descontar na partida que zerou os pontos nem nas derrotas protegidas.

### 12.4. Sequência completa

| Etapa   | Evento                           | Patente após o evento | PDL | Proteções restantes |
| ------- | -------------------------------- | ---------------------- | --: | --------------------: |
| Início | Entrada em Ouro 2                | Ouro 2                 |   5 |                     1 |
| 1       | Derrota −22                     | Ouro 2                 |   0 |                     1 |
| 2       | Derrota −20                     | Ouro 2                 |   0 |                     0 |
| 3       | Vitória +18                     | Ouro 2                 |  18 |                     0 |
| 4       | Derrota −18                     | Ouro 2                 |   0 |                     0 |
| 5       | Derrota −19                     | Ouro 1                 |  81 |                     3 |
| 6       | Derrota −35                     | Ouro 1                 |  46 |                     3 |
| 7       | Derrota −35                     | Ouro 1                 |  11 |                     3 |
| 8       | Derrota −20                     | Ouro 1                 |   0 |                     3 |
| 9–11   | Três derrotas iniciadas em zero | Ouro 1                 |   0 |           2 → 1 → 0 |
| 12      | Derrota −45, incluindo multa    | Prata 3                |  60 |                     1 |

Na etapa 3, a vitória não recarrega a proteção. Na etapa 5, vale a perda de 19 daquela partida. Na etapa 12, a queda cruza a fronteira de liga e também elimina eventual vantagem de MD3.

## 13. Liga Campeão

Campeão é uma única patente, sem divisão e sem teto competitivo de PDL. Ao vencer a MD3 de Diamante 3, aplicam-se o excedente normal e as três proteções de entrada.

- Acumulado final 204 → Campeão com 104 PDL. Não abre outra série.
- Campeão com 97 e ganho de 20 → 117 PDL, sem promoção.
- Campeão com 12 e perda de 45 → 0 PDL, sem queda nessa partida.
- Campeão com 0, sem proteção, e perda de 19 → Diamante 3 com 81 PDL e 1 proteção.

Dentro de Campeão, o maior PDL vem antes. Não há título reservado a uma quantidade fixa de jogadores. **Ninguém recebe Campeão diretamente na MD5**, nem mesmo quem encerrou a temporada anterior nessa patente.

## 14. Derrota comum e abandono

O motor não observa a partida nem mede desconexões. A integração informa o resultado e o indicador `Abandoned`. Uma rendição registrada como derrota comum não recebe multa. Uma interrupção que não foi declarada abandono não gera penalidade por si só.

| Situação             | MMR                     | PDL                                     | Efeito adicional                                                      |
| ---------------------- | ----------------------- | --------------------------------------- | --------------------------------------------------------------------- |
| Derrota comum          | Variação normal       | Perda normal se já classificado        | Conta derrota na MD3.                                                 |
| Abandono durante a MD5 | Variação normal − 15 | Nenhuma perda de PDL                    | Conta na MD5. Se for a quinta, a multa já afeta a patente calculada. |
| Abandono após a MD5   | Variação normal − 15 | Perda normal mais 10 de desconto        | Respeita a trava, as proteções e o piso.                            |
| Abandono durante a MD3 | Variação normal − 15 | Desconta a perda e mais 10 do acumulado | Soma uma derrota à série.                                           |

No multiplayer, o abandono exige `Loss` e a última colocação da mesa. A multa é individual, cobrada **uma vez por partida**, e não uma vez por adversário.

### Comparação entre desistência e abandono

Com 1000 MMR, Prata 2 com 50 PDL, adversário de 1000 e K = 30, a equivalência é 1050. O ajuste é −2, então a perda normal é de 22 PDL.

| Desfecho      |              MMR final |          PDL finais |
| ------------- | ---------------------: | ------------------: |
| Derrota comum |       1000 − 15 = 985 |       50 − 22 = 28 |
| Abandono      | 1000 − 15 − 15 = 970 | 50 − 22 − 10 = 18 |

Outros limites importantes:

- Estreante com 800 contra 800, abandono na primeira: `800 − 60 − 15 = 725`, progresso 1/5, sem dívida de PDL.
- Fora da calibração, a maior perda calculada por abandono é `35 + 10 = 45`. Na calibração após a MD5, uma perda de 60 pode virar 70.
- Com 2 PDL, um desconto de 45 deixa 0; o saldo visível só diminui 2. A multa de MMR continua integral.
- Ouro 2 com 0 PDL, sem proteção, perda comum de 19: cairia com 81. Com abandono, perde 29 e cai com 71.

## 15. Temporadas e instante de encerramento

Uma conta administradora abre a primeira temporada. Ela começa no instante da abertura e pode ficar sem data final. O último dia, quando definido, é **inclusivo no horário de Brasília** (`America/Sao_Paulo`). A sucessora começa à meia-noite do dia seguinte.

O administrador pode ajustar a data enquanto a temporada for a vigente. O último dia não pode ser anterior ao dia atual de Brasília. Agendar a sucessora não encerra antecipadamente a competição nem inicia uma segunda classificação em paralelo.

### Exemplo de virada

Se 31 de março for o último dia da temporada 1:

| Início     | Encerramento oficial | Processamento  | Temporada que recebe o resultado |
| ----------- | -------------------- | -------------- | -------------------------------- |
| 31/03 23:40 | 31/03 23:59:59       | 01/04 00:00:04 | 1                                |
| 31/03 23:40 | 01/04 00:00:00       | 01/04 00:00:00 | 2                                |
| 31/03 23:40 | 01/04 00:12:00       | 01/04 00:12:00 | 2                                |

É o **fim**, não a entrada na fila, o início da partida ou o instante da gravação, que determina a temporada. Uma partida iniciada antes da abertura da primeira temporada e encerrada depois dela já pode pontuar. Não há recálculo retroativo das que terminaram antes.

### O que atravessa a virada?

| Informação                                                 | Nova temporada                                                        |
| ------------------------------------------------------------ | --------------------------------------------------------------------- |
| MMR                                                          | Passa pelo reset parcial de cada virada.                              |
| Total de partidas do rating                                  | Continua acumulado.                                                   |
| Patente de referência                                       | Guarda a última patente de uma temporada em que concluiu a MD5.      |
| Contador da temporada                                        | Volta a 0/5, independentemente de quantas classificatórias faltavam. |
| PDL, proteções, MD3, acumulado e vantagem                  | Não são transferidos.                                               |
| Posição e data de desempate                                | Nova classificação apenas ao concluir a MD5.                        |
| Registros das temporadas anteriores e resultados históricos | Permanecem separados.                                                 |

Se uma temporada termina com MD3 1×1 em Ouro 3, a referência é Ouro 3. Não se presume vitória ou derrota na série. Se termina com MD5 4/5, não surge uma patente nova; o MMR obtido nas quatro partidas é preservado para o reset individual.

## 16. Mediana e reset parcial do MMR

### 16.1. Como se escolhe o centro

Para cada **jogo, categoria e temporada encerrada**:

1. Selecionar somente jogadores com pelo menos cinco partidas naquele rating naquela temporada. Alguém em MD3 já está classificado e participa.
2. Usar o **MMR final** de cada classificado uma vez. Cinco ou quinhentas partidas dão o mesmo peso à pessoa.
3. Ordenar os valores. Com quantidade ímpar, escolher o central; com quantidade par, tirar a média dos dois centrais.
4. Sem classificados, repetir o último centro disponível **do mesmo rating**. Se nunca houve um, usar 800.

| MMRs elegíveis, em ordem      | Centro | Motivo                                                 |
| ------------------------------ | -----: | ------------------------------------------------------ |
| 700, 710, 720, 900, 1970       |    720 | O terceiro é o central; a média de todos seria 1000. |
| 775, 1225                      |   1000 | Média dos dois únicos.                               |
| 650, 900, 1101, 2100           | 1000,5 | Média de 900 e 1101, sem arredondar.                  |
| 1185                           |   1185 | Um único classificado.                                |
| Nenhum; centro anterior 1000,5 | 1000,5 | Repete o último centro.                               |
| Nenhum; sem centro anterior    |    800 | Valor inicial do sistema.                              |

Não se usa a faixa mais povoada, o Elo visível, o total de partidas nem a mediana global da plataforma. Quem terminou com 4/5 e 1900 MMR não entra na mediana, mas seu próprio reset parte de 1900.

### 16.2. Peso do histórico

```text
Novo MMR = (2 × MMR anterior + centro da temporada encerrada) / 3
```

O histórico individual pesa dois terços; o centro, um terço. Com centro 900:

| MMR anterior | Após uma virada | Interpretação                                  |
| -----------: | ---------------: | ------------------------------------------------ |
|          600 |              700 | Aproxima-se do centro por baixo.                 |
|          900 |              900 | Não se altera nessa virada.                     |
|         1500 |             1300 | Aproxima-se do centro por cima.                  |
|         3000 |             2300 | O teto visível de Diamante 1 não limita o MMR. |

Um estreante sem estado anterior começa em 800, não na mediana dos veteranos. Não recebe resets referentes a temporadas em que aquele rating ainda não existia para ele.

### 16.3. Várias viradas

O sistema aplica **uma fórmula por temporada encerrada**, em ordem cronológica, mesmo sem partidas no intervalo. Não se aplica apenas o centro mais recente várias vezes.

| Etapa              | MMR de entrada | Centro | MMR de saída |
| ------------------ | -------------: | -----: | ------------: |
| Fim da temporada 1 |           1400 |   1400 |          1400 |
| Fim da temporada 2 |           1400 |    800 |          1200 |
| Fim da temporada 3 |           1200 |    900 |          1100 |

Ao retornar na temporada 4, o jogador entra na MD5 com 1100. O fato de a primeira virada não ter mudado o valor não permite ignorar as seguintes.

### 16.4. Quando os centros são gravados

A virada de calendário não exige reescrever todas as contas. A fila e o processamento do resultado consultam o mesmo histórico. Na primeira necessidade de reset, a plataforma calcula os centros encerrados que faltam, em ordem, e os persiste por jogo, categoria e temporada.

A operação usa uma trava por jogo e categoria e verifica novamente o que já foi gravado. A integração pode impedir a consolidação enquanto houver resultados anteriores pendentes. Isso evita usar uma mediana incompleta e permite tentar novamente depois da regularização. A consulta não cria partidas nem registros individuais fictícios para temporadas puladas.

## 17. Reposicionamento e inatividade

Ao concluir a MD5, calcula-se primeiro a patente sugerida pelo **MMR atualizado**, respeitando o teto de Diamante 1. Se houver uma patente anterior, aplicam-se os limites abaixo.

```text
P = Tier da última patente concluída ao fim de uma temporada
I = temporadas inteiras consecutivas sem jogar esse rating antes do retorno

Sugestão = limitar(piso(MMR pós-MD5 / 100), 0, 18)
Piso     = máximo(0, P − 3 × (1 + I))
Teto     = mínimo(P, 18)
Destino  = limitar(Sugestão, Piso, Teto)
```

Sem `P`, vale só a sugestão. Em todos os casos o destino começa com **10 PDL** e as proteções da patente. O piso é uma garantia mínima, não uma queda automática.

### 17.1. Exemplos de limites

| Patente anterior | Temporadas inteiras sem jogar | MMR após a MD5 | Piso       | Teto       | Resultado  |
| ---------------- | ----------------------------: | --------------: | ---------- | ---------- | ---------- |
| Ouro 2           |                             0 |            1850 | Prata 2    | Ouro 2     | Ouro 2     |
| Ouro 2           |                             0 |            1150 | Prata 2    | Ouro 2     | Prata 3    |
| Ouro 2           |                             0 |             600 | Prata 2    | Ouro 2     | Prata 2    |
| Ouro 2           |                             1 |             600 | Bronze 2   | Ouro 2     | Bronze 2   |
| Platina 3        |                             0 |             700 | Ouro 3     | Platina 3  | Ouro 3     |
| Platina 3        |                             1 |             700 | Prata 3    | Platina 3  | Prata 3    |
| Platina 3        |                             2 |             700 | Bronze 3   | Platina 3  | Bronze 3   |
| Madeira 2        |                             4 |           −200 | Madeira 1  | Madeira 2  | Madeira 1  |
| Diamante 3       |                             0 |            2400 | Platina 3  | Diamante 1 | Diamante 1 |
| Campeão         |                             0 |             800 | Diamante 1 | Diamante 1 | Diamante 1 |
| Campeão         |                             1 |             800 | Platina 1  | Diamante 1 | Platina 1  |
| Campeão         |                             1 |            2500 | Platina 1  | Diamante 1 | Diamante 1 |

Para quem terminou Campeão e volta na temporada imediatamente seguinte, piso e teto coincidem: `21 − 3 = 18`. A MD5 ainda é importante porque os resultados alteram o MMR e, portanto, o pareamento e os próximos ganhos e perdas.

### 17.2. Não concluir a MD5 não é o mesmo que ficar inativo

Dois jogadores terminaram a temporada 1 em Platina 3. Ambos concluem a MD5 da temporada 3 com MMR 800.

| Situação na temporada 2          | Referência na temporada 3 | Queda máxima | Destino |
| ---------------------------------- | -------------------------- | ------------: | ------- |
| Nenhuma partida nesse rating       | Platina 3                  |   6 divisões | Prata 3 |
| Uma a quatro partidas nesse rating | Platina 3                  |   3 divisões | Ouro 3  |
| Jogou somente em outra categoria   | Platina 3                  |   6 divisões | Prata 3 |

Uma única partida interrompe a sequência de inatividade **daquele rating**, mas não inventa uma nova patente. Se o jogador ficou duas temporadas sem jogar, fez 2/5 na seguinte e voltou na próxima, o limite volta a três divisões sobre a última patente concluída. Ele começa em 0/5, não em 2/5.

## 18. Ranking e desempates

A tabela usa a temporada vigente, o jogo e a categoria selecionada. Só aparecem jogadores que concluíram a MD5. A ordenação é feita **antes da paginação**, com 20 jogadores por página e posições consecutivas a partir de 1.

1. Maior patente (`Tier`).
2. Na mesma patente, quem está em MD3 vem antes de quem tem PDL normais.
3. Entre jogadores em MD3, mais vitórias; em seguida, menos derrotas.
4. Fora da MD3, mais PDL.
5. Persistindo empate, primeiro quem atingiu aquela classificação visível há mais tempo.
6. Com o mesmo instante, identificador do jogador em ordem crescente, para manter a ordem determinística.

O MMR, o acumulado da MD3, o nome do jogador, as proteções e o número de partidas não servem como desempate. Uma vitória automática da MD3 vale no placar como qualquer outra.

### 18.1. Exemplo de classificação

Todos os horários são do mesmo dia. A tabela já está na ordem correta.

| Posição | Jogador | Patente | Situação | Atingida às | Por que está aqui                           |
| --------: | ------- | ------- | ---------- | ------------ | -------------------------------------------- |
|         1 | Ana     | Ouro 1  | 0 PDL      | 16:00        | Patente superior a qualquer Prata 3.         |
|         2 | Beto    | Prata 3 | MD3 1×0   | 15:40        | Uma vitória e nenhuma derrota.              |
|         3 | Caio    | Prata 3 | MD3 1×1   | 12:00        | Mais vitórias que quem está 0×0.          |
|         4 | Dani    | Prata 3 | MD3 0×0   | 14:00        | Menos derrotas que quem está 0×1.          |
|         5 | Eva     | Prata 3 | MD3 0×1   | 10:00        | Atingiu o mesmo placar antes de Fábio.      |
|         6 | Fábio  | Prata 3 | MD3 0×1   | 11:00        | A série vem antes de 99 PDL.                |
|         7 | Gabi    | Prata 3 | 99 PDL     | 09:00        | Chegou a 99 antes de Hugo.                   |
|         8 | Hugo    | Prata 3 | 99 PDL     | 09:20        | Mais PDL que Iara.                           |
|         9 | Iara    | Prata 3 | 98 PDL     | 08:30        | O horário só desempata situações iguais. |

### 18.2. Quando a data de prioridade muda

`RankedAt` registra o instante oficial em que a situação competitiva atual foi alcançada. **Não é a hora da última partida nem a hora em que a tabela foi consultada.**

| Evento                                                     | Atualiza a data?                |
| ---------------------------------------------------------- | ------------------------------- |
| Termina a MD5                                              | Sim, primeira entrada pública. |
| Muda de patente, mesmo mantendo o mesmo número de PDL     | Sim.                            |
| Ganha ou perde PDL visíveis                               | Sim.                            |
| Entra em MD3, muda o placar ou sai da série               | Sim.                            |
| Empata e continua com 99 PDL, mesmo mudando o MMR          | Não.                           |
| Empata em MD3 e muda apenas o acumulado                    | Não.                           |
| Perde uma proteção e continua na mesma patente com 0 PDL | Não.                           |
| Outro jogador passa à frente e muda sua posição ordinal | Não.                           |

Se Gabi empata às 10:00 e continua com 99, mantém a prioridade das 09:00. Se cai para 98 e volta a 99 às 11:00, Hugo passa a ter prioridade. O mesmo vale para um placar de MD3 que se repete em outra tentativa.

Quando há histórico completo desde a quinta partida, a migração de registros antigos reconstrói a data da última mudança visível. Sem data verificável, o registro antigo fica antes dos datados em caso de igualdade, com desempate por identificador entre os sem data, até a próxima mudança visível.

## 19. O que o jogador vê

| Estado                  | Patente pública         | PDL públicos | Placar da MD3       | Ranking                |
| ----------------------- | ------------------------ | ------------- | ------------------- | ---------------------- |
| Sem temporada           | Não                     | Não          | Não                | Sem competição ativa |
| MD5 de 0/5 a 4/5        | Não                     | Não          | Não                | Fora                   |
| Classificado sem série | Liga e divisão          | Sim           | Não                | Dentro                 |
| MD3                     | Liga e divisão 3 atuais | Não          | Sim, inclusive 0×0 | Dentro                 |
| Campeão                | Liga, sem divisão       | Sim           | Não                | Dentro                 |

O perfil mostra o progresso da temporada atual. Uma categoria sem partidas começa visualmente em 0/5, inclusive para quem tem histórico em outras temporadas. Isso não revela qual MMR será usado na fila.

O resumo público contém categoria, partidas da temporada, liga, divisão, PDL visíveis, vitórias e derrotas da série e proteções. Na interface, o placar substitui os PDL durante a MD3. O resumo individual da partida inclui também temporada, variação exibível e indicação de abandono.

**Não são públicos:** MMR, mediana usada no reset, acumulado da MD3, vantagem futura, experiência total da trajetória, patente anterior, inatividade e data usada para desempate. O resultado individual de uma partida pertence ao participante. A consulta histórica usa a fotografia do resultado daquela partida, não a classificação atual.

### Variação calculada, saldo e `PdlChange`

O novo estado é a fonte de verdade. `PdlChange` é apenas a variação a exibir. **`null` significa que não se deve mostrar uma variação; `0` é uma variação visível de zero.**

| Antes                     | Evento       | Depois                       | `PdlChange` |
| ------------------------- | ------------ | ---------------------------- | ------------: |
| MD5 4/5                   | Vitória     | Primeira patente com 10      |      `null` |
| Ouro 1, 40                | Vitória +18 | Ouro 1, 58                   |           +18 |
| Ouro 1, 2                 | Derrota −22 | Ouro 1, 0                    |           −2 |
| Ouro 1, 0, com proteção | Derrota −22 | Ouro 1, 0, uma carga a menos |             0 |
| Ouro 1, 95                | Vitória +7  | Ouro 2, 5                    |            +7 |
| Ouro 2, 0, sem proteção | Derrota −19 | Ouro 1, 81                   |      `null` |
| Ouro 3, 99                | Vitória +20 | Abre MD3                     |      `null` |
| MD3 1×0                  | Vitória     | Promoção de liga           |      `null` |
| MD3 0×1                  | Derrota      | Retorna ao saldo visível    |      `null` |

Em uma promoção entre divisões sem MD3, aparece o ganho calculado, não a diferença entre os dois saldos nem o complemento dado pelo piso de 5. Se qualquer lado da transição estiver em MD3, a variação é omitida. A aplicação não deve somá-la novamente ao saldo retornado.

## 20. Uma partida completa dos dois lados

Lia vence Rui. Ambos estão classificados, fora de série e já disputaram mais de 20 partidas. Não houve abandono.

| Antes         |    Lia |       Rui |
| ------------- | -----: | --------: |
| MMR           |   1540 |      1640 |
| Patente       | Ouro 2 | Platina 2 |
| PDL           |     98 |        40 |
| Equivalência |   1398 |      1640 |
| K             |     30 |        30 |

**MMR.** Lia tinha expectativa de aproximadamente 35,99%. Ganha `30 × (1 − 0,359935…) ≈ 19,20`. Rui tinha expectativa de 64,01% e perde cerca de 19,20. Os novos MMRs são aproximadamente 1559,20 e 1620,80.

**PDL de Lia.** Usa os antigos 1540 e 1640. Convergência `(1540 − 1398)/25 = 5,68`, dificuldade `(1640 − 1540)/40 = 2,5`. Ganha `arredondar(20 + 8,18) = 28`. O bruto é 126. Entra em **Ouro 3 com 26 PDL e 1 proteção**. A variação exibida é +28.

**PDL de Rui.** Convergência zero, dificuldade `(1540 − 1640)/40 = −2,5`. Perde `arredondar(20 − (−2,5)) = 23`. Permanece em **Platina 2 com 17 PDL**, mantendo suas proteções. A variação exibida é −23.

**Ranking.** Os dois alteraram sua classificação visível e recebem a data de encerramento. Rui continua à frente porque sua patente é maior. Os ganhos e perdas de PDL não precisam se compensar.

## 21. Contrato de integração

### 21.1. Responsabilidades

| Componente             | Responsabilidade                                                                                                                      |
| ---------------------- | ------------------------------------------------------------------------------------------------------------------------------------- |
| Integração do jogo   | Escolher a chave do rating, garantir a validade do resultado, informar participantes, colocação, desfecho e abandono.               |
| Plataforma             | Determinar temporada, carregar histórico, calcular e guardar medianas, administrar a fila, persistir resultados e ordenar o ranking. |
| `Monteverso.Ratings` | Calcular MMR, PDL, séries, proteções, promoções, rebaixamentos e reposicionamento a partir dos dados fornecidos.                 |

A biblioteca não acessa banco, rede, relógio, fila, contas ou regras de jogo. A mesma entrada produz o mesmo resultado. O motor trabalha com registros imutáveis e ordena internamente os participantes por identificador antes das comparações.

### 21.2. Exemplo mínimo em C#

```csharp
using Monteverso.Ratings;

var resultados = RatingEngine.Calculate([
    new Participant("a", new RatingState(), 0, 1, Outcome.Win),
    new Participant("b", new RatingState(), 0, 2, Outcome.Loss)
]);

var vencedor = resultados["a"];
var perdedor = resultados["b"];
```

Na próxima partida da mesma temporada, usar os estados retornados e `RatingGames = 1` para ambos, não os estados iniciais. Em uma nova temporada, primeiro aplicar `NextSeason(centros)` ao último estado, com os centros em ordem cronológica. Não aplicar o reset novamente a um estado que já pertence à temporada atual.

| Saída                                              | `vencedor` | `perdedor` |
| --------------------------------------------------- | -----------: | -----------: |
| `State.Mmr`                                       |          860 |          740 |
| `State.Games`                                     |            1 |            1 |
| `State.Placed`                                    |    `false` |    `false` |
| `State.League`, `State.Division`, `State.Pdl` |     `null` |     `null` |
| `PdlChange`                                       |     `null` |     `null` |

### 21.3. Estado, entradas e saídas

| Informação                                      | Significado                                                                         |
| ------------------------------------------------- | ----------------------------------------------------------------------------------- |
| `Participant.Id`                                | Identificador distinto dentro da mesa. É também a chave do resultado.             |
| `Participant.State`                             | Estado pré-partida daquele rating, já ajustado à temporada.                      |
| `Participant.RatingGames`                       | Total anterior daquela trajetória; fornecido pela integração, não pelo cliente. |
| `Participant.Place`, `Outcome`, `Abandoned` | Colocação, resultado para PDL e indicador de multa.                               |
| `RatingState.Mmr`, `Games`                    | Habilidade privada e partidas da temporada.                                         |
| `Tier`, `Points`                              | Índice da patente e saldo interno, inclusive o acumulado de MD3.                   |
| `Shields`                                       | Cargas ainda disponíveis, não o máximo da patente.                               |
| `SeriesWins`, `SeriesLosses`                  | Ambos nulos fora da série. `0` e `0` significam série ativa.                  |
| `RetryAdvantage`                                | Direito à vantagem na tentativa de promoção da liga atual.                       |
| `PreviousTier`                                  | Última patente concluída de referência, ou `null` quando nunca houve uma.      |
| `InactiveSeasons`                               | Temporadas inteiras inativas anteriores ao retorno, usadas no piso da MD5.          |
| `Placed`, `League`, `Division`, `Pdl`     | Projeções derivadas do estado para a classificação pública.                    |
| `RatingChange.State`, `PdlChange`             | Novo estado completo e variação opcional de exibição.                           |

### 21.4. Validações e invariantes

- A mesa precisa de dois ou mais participantes, estados presentes, identificadores não vazios e distintos e pelo menos um primeiro colocado. A comparação de identificadores é ordinal.
- As colocações vão de 1 ao número de participantes. Empates são permitidos. Em duelos, vitória, derrota ou empate precisam corresponder às posições. Abandono exige derrota e a pior colocação informada.
- O MMR e os centros de reset devem ser finitos. O total da trajetória não pode ser menor que o contador da temporada. Contadores e inatividade não podem ser negativos.
- A patente atual e a anterior, se houver, devem existir. As proteções vão de zero ao máximo da patente. Ao ler estados antigos com proteções em excesso, a persistência reduz o excesso sem restaurar cargas gastas.
- Antes da classificação, a patente interna e os pontos são zero, sem proteção, MD3 ou vantagem. Fora da MD3, o saldo é não negativo e fica abaixo de 100, exceto em Campeão.
- Uma MD3 ativa só existe em divisão 3. Os dois componentes do placar são 0 ou 1. Chegar a 2 resolve a série na mesma operação. O acumulado pode ser negativo.
- `NextSeason` exige ao menos uma virada. O motor rejeita entradas inválidas em vez de devolver uma atualização parcial. A integração ainda deve conferir a origem da mesa e a categoria: o motor não recebe chaves de jogo ou temporada para verificar se foram misturadas.

### 21.5. Persistência e processamento único

1. Identificar a partida, proteger seu encerramento contra processamento simultâneo e verificar se o resultado já foi pontuado.
2. Determinar a temporada pelo instante oficial. Carregar os participantes do mesmo jogo e categoria, sem incluir temporadas futuras. O histórico soma as partidas e reconstitui a inatividade, inclusive em requisições separadas durante a MD5.
3. Aplicar uma vez os resets faltantes. A fila usa o mesmo cálculo de MMR que a gravação do resultado.
4. Enviar a mesa completa a `RatingEngine.Calculate` **uma única vez**. Nunca atualizar um jogador e depois usar o novo MMR dele para calcular o adversário.
5. Aplicar cada estado ao registro da temporada com `PlayerRating.Apply(estado, instanteDeEncerramento)`. Guardar o resumo da partida sem expor o estado privado.
6. Confirmar a partida e todos os ratings na mesma transação. Se uma gravação falhar, nenhuma parte do resultado deve ficar confirmada isoladamente. Uma repetição após falha não deve cobrar duas multas ou contar duas partidas.

`Calculate` é puro, mas não sabe se uma partida já foi registrada. **A garantia de pontuar uma única vez pertence à integração**, não à fórmula de Elo.

## 22. Referências e casos de verificação

Os links abaixo apontam para as definições e os cenários automatizados que ajudam a conferir uma mudança de regra.

| Assunto                                            | Implementação                                                                                                                                                        | Casos de verificação                                                                                                                                                         |
| -------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| Mesa completa, K individual e resultados por pares | [RatingEngine.cs](../RatingEngine.cs)                                                                                                                                   | [RatingEngineTests.cs](../../../tests/Monteverso.IntegrationTests/RatingEngineTests.cs): 20ª e 21ª partidas, fatores diferentes, permutações da mesa e entradas inválidas. |
| Expectativa, convergência, limites e multas       | [RatingRules.cs](../RatingRules.cs)                                                                                                                                     | [RatingTests.cs](../../../tests/Monteverso.IntegrationTests/RatingTests.cs): expectativa, ajuste, empates e arredondamentos.                                                    |
| Patentes, séries, escudos, quedas e MD5           | [RatingState.cs](../RatingState.cs)                                                                                                                                     | [RatingProgressionTests.cs](../../../tests/Monteverso.IntegrationTests/RatingProgressionTests.cs): fronteiras, sequências, excedentes, quedas e inatividade.                   |
| Histórico e centros por temporada                 | [RatingHistory.cs](../../Monteverso.Api/Platform/Ratings/RatingHistory.cs) · [Seasons.cs](../../Monteverso.Api/Platform/Ratings/Seasons.cs)                             | [RatingQueriesTests.cs](../../../tests/Monteverso.IntegrationTests/RatingQueriesTests.cs): medianas pares, ímpares e ausentes, viradas puladas e concorrência.                |
| Classificação pública e desempate               | [PlayerRating.cs](../../Monteverso.Api/Platform/Ratings/PlayerRating.cs) · [RatingService.cs](../../Monteverso.Api/Platform/Ratings/RatingService.cs)                   | [RatingQueriesTests.cs](../../../tests/Monteverso.IntegrationTests/RatingQueriesTests.cs): 99 PDL, MD3, prioridade histórica, paginação e privacidade.                       |
| Pareamento e gravação                            | [LobbyService.cs](../../Monteverso.Api/Platform/Lobby/Application/LobbyService.cs) · [AppDbContext.cs](../../Monteverso.Api/Infrastructure/Persistence/AppDbContext.cs) | [RatedMatchTests.cs](../../../tests/Monteverso.IntegrationTests/RatedMatchTests.cs): isolamento, histórico imutável, falha de gravação e nova tentativa.                    |

Para verificar apenas as regras do motor e as simulações determinísticas, a partir da raiz do repositório da API:

```powershell
dotnet test .\tests\Monteverso.IntegrationTests -c Release --filter "FullyQualifiedName~RatingTests"
```

Essa seleção não substitui os testes de banco, fila, concorrência e ranking. Os pré-requisitos e o comando da suíte completa estão em [Build e testes](../../../README.md#build-e-testes).
