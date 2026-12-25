# 03 — Ouvir sons

Uma **ação de evento**: `Eventos/sound.played/OnSoundPlayed.cs` com `[OnEvent("sound.played")]`.

O que mostra:

- a pasta do evento tem o nome do tipo (`Eventos/sound.played/`) e a classe declara o mesmo tipo no atributo;
- `e.ToHeardSound(posicaoDoOuvinte)`: som, categoria, volume e distância num objeto só;
- estado com dicionário (`ctx.State.Get("porCategoria", new Dictionary<string, long>())`);
- reagir a um evento chamando o jogo (`Player.LookAtAsync`) com tratamento de erro.

Capacidades: `perception.hearing` (sem ela o evento não chega). Opcionais: `player.query` (distância) e
`player.look` (virar a câmera).

No mock, os NPCs fazem sons de tempos em tempos (o zumbi faz sons `hostile`); pular, apanhar e falar também
fazem barulho.
