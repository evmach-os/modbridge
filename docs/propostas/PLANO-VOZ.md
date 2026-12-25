# Voz da companheira: levantamento e proposta

22/12/2026. A voz foi implementada na v0.6.0 ([AUDIO.md](../AUDIO.md)). No levantamento, os modelos locais foram testados neste computador; os online, só pela
documentação oficial, sem chamada paga.

## Decisão (22/12/2026)

As seções abaixo desta são o levantamento da primeira rodada e ficam como histórico. Depois de quatro rodadas ouvidas pelo
dono do projeto, ficou assim:

- **Modelo local: VoxCPM2** (OpenBMB, Apache-2.0), sem Python, pelo audio.cpp (Apache-2.0), que o motor-llm baixa, abre e fecha.
- **A emoção vem de gravações de gente atuando**, uma por emoção. Descrever a emoção por texto soou falso em todos os modelos.
- **Nenhuma voz vai no pacote.** Cada pessoa importa ou grava a sua, com guia e roteiro na tela Voz do motor-llm.
- **Rápido** (10 passos) ou **Qualidade** (25); 16 quase não mudava. O Automático mede a placa e escolhe.
- **Voz online** é sempre uma opção, e o texto e a voz se escolhem em separado (texto online com voz local, por exemplo).

| Nível | Pesos | Placa | RTX 3080 Ti, por segundo de fala |
|---|---|---|---|
| Baixo | VoxCPM2 Q4 | 2,5 GB | 0,2 s (Rápido) · 0,4 s (Qualidade) |
| Médio | VoxCPM2 Q8 | 3,6 GB | 0,2 s (Rápido) · 0,4 s (Qualidade) |

O primeiro som sai em 0,1 a 0,4 s nessa placa. Só no processador é inviável: 16 s por segundo de fala.

Reprovados de ouvido: Qwen3-TTS (sotaque de Portugal), Chatterbox (picotado e granulado) e Canora (sem emoção).

Limites: numa placa de 8 GB, o Gemma E2B e a voz leve só cabem juntos com um jogo de até uns 2,7 GB. A mesma voz pode sair
ruim com alguma semente; por isso a tela pede para ouvir cada emoção e tem o botão "Outra tomada".

## Resposta curta

- **Local dá**, com interpretação e com a voz sempre igual. Não precisa ser online.
- A voz muda de uma vez para outra porque o modelo **inventa a voz de novo a cada fala**, a partir da descrição. O conserto é
  criar a voz **uma vez**, guardar e usar sempre a mesma gravação como referência.
- **Recomendo o Qwen3-TTS local como padrão** e um provedor online como opção, escolhidos numa configuração "voz" do motor-llm
  separada do modelo de texto e visão.
- Modelos muito leves, só no processador, mantêm a voz, mas **quase não interpretam**. Servem de reserva.

## Ouça

Os áudios ficam só na máquina onde foram gerados (`docs/propostas/voz/`, fora do git).

A mesma personagem, inventada para o teste, em seis falas: neutra, alegre, sussurro, raiva, medo e triste.

| Arquivo | O que é |
|---|---|
| ref-lucy.mp3 | A voz criada, usada como referência |
| 1-descrita-a-cada-fala.mp3 | **O problema de hoje:** a voz é descrita em toda fala |
| 2-voz-fixa.mp3 | Referência fixa, sem dizer a emoção |
| 3-voz-fixa-com-instrucao.mp3 | Referência fixa + instrução de emoção |
| 4-voz-fixa-banco-de-emocoes.mp3 | **Recomendado:** uma referência da personagem para cada emoção |
| 5-voz-pronta-com-instrucao.mp3 | Voz pronta do Qwen ("Serena") + instrução; não é brasileira de origem |
| 6-voz-fixa-modelo-leve.mp3 | Como o 2, no modelo menor (0.6B) |
| 7-kokoro-cpu.mp3 · 8-supertonic-cpu.mp3 · 9-pocket-cpu.mp3 | Modelos leves, só no processador |

Os números abaixo não dizem se a atuação convence nem se há sotaque. **Isso só o seu ouvido decide.**

## O que foi medido

"Mesma voz" compara as seis falas entre si, de 0 a 1. O pior par é o que mais importa: é quando ela parece outra pessoa.

| Opção | Mesma voz: média | Mesma voz: pior par | Palavras erradas | Tempo para gerar 1 s de fala | Placa de vídeo |
|---|---|---|---|---|---|
| 1. Descrita a cada fala | 0,89 | **0,69** | 1,8% | 0,41 s | 4,5 GB |
| 2. Voz fixa | 0,98 | 0,96 | 3,6% | 0,41 s | 4,7 GB |
| 3. Voz fixa + instrução | 0,97 | 0,93 | 0% | 0,42 s | 4,7 GB |
| 4. Voz fixa + banco de emoções | 0,96 | 0,92 | 1,8% | 0,42 s | 4,6 GB |
| 5. Voz pronta + instrução | 0,93 | 0,87 | 0% | 0,41 s | 4,3 GB |
| 6. Voz fixa, modelo leve | 0,97 | 0,95 | 0% | 0,38 s | 2,8 GB |
| 7. Kokoro | 0,96 | 0,93 | 0% | 0,29 s | não usa |
| 8. Supertonic 3 | 0,98 | 0,96 | 1,8% | 0,29 s | não usa |
| 9. Pocket TTS | 0,93 | 0,89 | 5,5% | 0,60 s | não usa |

O tom médio da voz mostra quem muda com a emoção: no banco de emoções ele vai de 196 a 269 Hz; no Kokoro, só de 175 a 187 Hz.

**Nas suas placas**

| | RTX 3080 Ti | GTX 1660 SUPER (modelo leve) |
|---|---|---|
| Começa a falar em | ~0,5 s | ~1,15 s |
| Gera mais rápido que a fala? | sim, 2,4× | no limite (0,96) |

- A 1660 pode ficar só com a voz e deixar a 3080 Ti para o jogo e a IA, mas sem folga: pode engasgar em falas longas.
- O programa oficial do Qwen é inviável aqui: **6 s para cada 1 s** de fala. Os números acima são do `faster-qwen3-tts`.

**Limites do teste:** só seis falas por opção e uma personagem; a nota de "mesma voz" vem de um modelo e serve para comparar
opções, não como prova (duas vozes diferentes chegaram a 0,92 entre si). Não foi testado com o jogo aberto.

## Modelos locais

| Modelo | Licença dos pesos | Interpretação em português | Situação |
|---|---|---|---|
| **Qwen3-TTS** 0.6B / 1.7B | Apache 2.0 | sim, por instrução ou referência | ativo |
| Chatterbox pt-BR | MIT | ajuste de intensidade | abandonado em agosto de 2026; não testado |
| MOSS-TTS | Apache 2.0 (a confirmar) | não documentada | ativo; não testado |
| Fish S2 Pro | **não comercial** | por marcas no texto | fora pela licença |
| Kokoro | Apache 2.0 | não | português do Brasil com 3 vozes |
| Supertonic 3 | OpenRAIL-M | poucas marcas | arquivado em setembro de 2026 |
| Pocket TTS | não encontrada | não documentada | ativo |

Para embutir no motor sem Python existe o [qwentts.cpp](https://github.com/ServeurpersoCom/qwentts.cpp) (MIT): C++, CUDA, Vulkan
ou CPU, voz salva em arquivo e semente fixa. O modelo leve compactado tem 0,95 GB e o maior, 2 GB, mais ~0,3 GB do decodificador.
**Ainda não compilei nem medi essa versão no Windows**; é o primeiro passo do plano.

## Provedores online

| Provedor | Português do Brasil | Emoção | Voz constante | 1.000 falas curtas |
|---|---|---|---|---|
| **ElevenLabs** v4 / v4 Turbo | "Portuguese" | marcas no texto | voz salva + estabilidade; não garante resultado idêntico | ~US$ 4,80 / 2,40 |
| **Gemini** 3.8 Flash TTS | "Portuguese" | estilo por fala e marcas | voz criada fica salva; expira após 1 ano sem uso | ~US$ 1 (dobra em 01/01/2027) |
| **Azure** MAI-Voice-2.1 | sim, com Luana, Caio e outros | ~19 estilos prontos | voz pronta fixa | preço não encontrado; em prévia |
| Cartesia Sonic 3.6 | "Portuguese" | controle **só em inglês** | versão congelada por data | ~US$ 2,30 a 3,90 |
| OpenAI | vozes otimizadas para inglês | por instrução | não informado | **desliga em 06/01/2027** |

Conta com falas de 60 letras (~4,5 s). Preços mudam: confira antes. Online, o texto de cada fala sai do computador, o que entra
no mesmo aceite dos outros modelos online. No plano grátis do Gemini, o Google usa o conteúdo para melhorar os produtos.

## Proposta

**No motor-llm** (é o lugar certo: ele já cuida de modelos, placas, chaves e aceite):

1. Uma escolha de **modelo padrão por função**: texto e visão, fala para texto, **voz** e 3D. Mudar um não mexe nos outros.
2. Voz com principal e reserva, por exemplo Qwen local e depois Kokoro, ou ElevenLabs e depois Qwen.
3. **Criar voz**: descreve, ouve algumas opções e escolhe uma. O motor monta o banco de emoções tentando várias vezes e ficando
   com as gravações mais parecidas com a voz escolhida. Foi o que fiz no teste.
4. Conferência automática: fala que sair diferente demais da referência é refeita antes de tocar.
5. Falas repetidas ("vamos", "cuidado") ficam guardadas: saem na hora e sempre iguais.

**No ModBridge**: a companheira escolhe a emoção junto com o texto, e o Studio toca a fala, com volume, botão de mudo e corte
quando você começa a falar. Desligado por padrão, como o microfone. O microfone ignora a voz dela, para ela não responder a si mesma.

**Ordem**

| Etapa | Entrega | Como saber que deu certo |
|---|---|---|
| 1 | qwentts.cpp compilado no Windows e medido nas duas placas | tempo igual ou melhor que o deste teste |
| 2 | Motor: modelo padrão por função, voz local, criar e guardar voz | mesma voz ≥ 0,92 no pior par, em 50 falas |
| 3 | ModBridge: a companheira fala no Studio, com emoção | começa a falar em até 1 s com o jogo aberto |
| 4 | Provedores online e reserva em CPU | testes com servidor falso; chave real é sua |
| 5 | Voz saindo da posição dela no jogo, com distância | conferido no Skyrim e no Minecraft |

**Risco principal:** jogo, IA de texto e voz dividindo a 3080 Ti. Se faltar memória, a saída é a voz na 1660.

Movimento dos lábios fica fora desta proposta.

## Regra de uso

Só vozes inventadas ou de quem autorizou. Clonar atores dos jogos ou pessoas reais sem permissão fica fora.

## Fontes

[Qwen3-TTS](https://github.com/QwenLM/Qwen3-TTS) · [faster-qwen3-tts](https://github.com/andimarafioti/faster-qwen3-tts) ·
[pesos para o qwentts.cpp](https://huggingface.co/Serveurperso/Qwen3-TTS-GGUF) · [Chatterbox](https://github.com/resemble-ai/chatterbox) ·
[MOSS-TTS](https://github.com/OpenMOSS/MOSS-TTS) · [Supertonic 3](https://huggingface.co/Supertone/supertonic-3) ·
[Kokoro, vozes](https://huggingface.co/hexgrad/Kokoro-82M/blob/main/VOICES.md) · [Pocket TTS](https://github.com/kyutai-labs/pocket-tts) ·
[Fish S2 Pro](https://huggingface.co/fishaudio/s2-pro) · [ElevenLabs, modelos](https://elevenlabs.io/docs/overview/models) e
[preços](https://elevenlabs.io/pricing/api) · [Gemini, voz](https://aistudio.google.com/docs/speech-generation) e
[preços](https://aistudio.google.com/docs/pricing) · [Azure MAI-Voice](https://learn.microsoft.com/en-us/azure/ai-services/speech-service/mai-voices) ·
[Cartesia, preços](https://cartesia.ai/pricing) e [emoção](https://docs.cartesia.ai/build-with-cartesia/sonic-3/volume-speed-emotion) ·
[OpenAI, voz](https://developers.openai.com/api/docs/guides/text-to-speech)
