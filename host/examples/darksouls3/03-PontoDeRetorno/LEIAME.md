# 03 — Ponto de retorno

Uma ação só, `ponto` (`Acoes/Assincronas/GoBack.cs`), para rodar pelo botão **Executar ação** do Studio:

- na primeira vez, marca onde você está;
- nas próximas, leva você de volta;
- com o argumento `marcar` = `true`, marca de novo.

Só volta na mesma área do mundo, porque o jogo carrega uma de cada vez, e sem inimigos a menos de 12 m. O lugar continua marcado depois
de fechar o jogo. Marque com os pés no chão: voltar a um lugar no ar derruba o personagem.

Capacidades: `player.query`, `player.teleport`, `world.query` e `npc.query`.

Compatível com outros jogos: sim (só usa a API genérica).
