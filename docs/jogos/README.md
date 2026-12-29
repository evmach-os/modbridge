# Guias por jogo

Uma pasta por jogo, só com o que é **específico** daquele jogo: versões suportadas, como instalar
e rodar o shim, capacidades, limitações e problemas próprios. O que vale para todos fica nos guias
gerais, e cada página de jogo aponta para eles:

- [COMO-RODAR.md](../COMO-RODAR.md): requisitos, bridge, host, Studio, benchmark, E2E, variáveis
  de ambiente, portas, logs, solução de problemas e uso de jogos **sem shim** (input e captura).
- [SCRIPTS.md](../SCRIPTS.md): como escrever scripts e projetos com o SDK.
- [STUDIO.md](../STUDIO.md): a IDE ModBridge Studio.
- [MIDIA.md](../MIDIA.md): prints, clipes de áudio e de vídeo (do bridge; valem em qualquer jogo).
- [IA.md](../IA.md): IA local pelo motor-llm — texto, visão e decisões, perfis e cérebros (do host; vale em
  qualquer jogo, com as capacidades que o contexto e as ferramentas usarem).

| Jogo | Guia | Situação | Sessão | O que funciona hoje |
| --- | --- | --- | --- | --- |
| Minecraft Java 26.4.1 (Fabric) | [minecraft/](minecraft/README.md) | **v0.1 verificada** | `minecraft-1` | Tudo: protagonista, mundo, NPCs, companheiro, percepção, eventos, input e captura |
| VRChat (Steam, PC; desktop ou VR) | [vrchat/](vrchat/README.md) | em implementação – protocolo 1.2 (**sem mod**: OSC oficial) | `vrchat-1` | Movimento, olhar relativo, pulo, chatbox, usar, parâmetros/emotes do avatar; "visão" pela captura de tela (sem NPCs nem mundo) |
| Skyrim Special Edition 1.7.104 (Steam) + SKSE64 2.3.1 | [skyrim/](skyrim/README.md) | **em implementação – fase 8** (instalador no Studio pronto; plugin, Papyrus e `.esp` em andamento) | `skyrim-1` (quando o plugin estiver pronto) | Instalar SKSE e ModBridge, `bAlwaysActive`, abrir com SKSE e remover pelo Studio; input virtual e captura (sem shim) |
| Baldur's Gate 3 | [bg3/](bg3/README.md) | planejado – fase 9 | nenhuma ainda | Só input virtual e captura (sem shim) |
| The Witcher 3 | [witcher3/](witcher3/README.md) | planejado – fase 10 | nenhuma ainda | Só input virtual e captura (sem shim) |
| Cyberpunk 2077 | [cyberpunk/](cyberpunk/README.md) | **em desenvolvimento – fase 11**, só na versão 2.51 | `cyberpunk-1`, com a DLL instalada | Jogador, NPCs, inventário, teleporte, [VR](cyberpunk/VR.md), input virtual e captura |
| Dark Souls III 1.15.2 (Steam) | [darksouls3/](darksouls3/README.md) | **funciona, só offline** | `darksouls3-1`, com o mod instalado | Jogador, inimigos e NPCs por perto (ler e comandar), inventário, comandos, teleporte, avisos na tela, chefes e fogueiras; jogar com amigos, com progresso dividido; DLSS, quadros gerados e baixa latência |
| Resident Evil 4 (2005) 1.1.0 (Steam) | [re4-2005/](re4-2005/README.md) | **em desenvolvimento** | uma, com o mod instalado | Câmera livre, mira andando, ações rápidas, teclado e mouse; jogador, inimigos, itens, teleporte e criar inimigos; DLSS e quadros gerados |
| Resident Evil 4 (remake) 22377325 (Steam) | [re4/](re4/README.md) | **em desenvolvimento** | nenhuma ainda | VR com os dois olhos na resolução do headset, armas no corpo e recarga manual |

Para quem vai implementar um shim: o código e o plano técnico de cada jogo ficam em
[`games/<jogo>/`](../../games/README.md) e o lado do bridge em `bridge/adapters/<jogo>/`. A ordem e
os critérios das fases estão no [ROADMAP.md](../ROADMAP.md). O que é comum a todos os jogos, e o que
cada um entrega para usar, está em [COMPARTILHADO.md](../COMPARTILHADO.md).
