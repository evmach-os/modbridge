# mb-dlss

O DLSS do ModBridge, em Direct3D 11 e 12. Não conhece nenhum jogo: recebe a imagem, a profundidade, os vetores de movimento e, quando
há traçado de raios, as camadas que o Ray Reconstruction pede.

| Módulo | O que faz |
| --- | --- |
| `service` | O que um adaptador usa em Direct3D 12: `configure` uma vez e `draw` a cada quadro (`draw_in`, se o jogo desenha um olho e depois o outro). Enquanto não está pronto, devolve `false` e vale o do jogo |
| `eyes` | Um DLSS por olho, cada um com o histórico dele |
| `crisp` | A nitidez depois do DLSS, em SDR e HDR, sem misturar os olhos. `service::sharpen` diz quanto |
| `layers` | O estado de cada textura, e as camadas lidas sem recorte e os vetores de movimento, separados por olho: juntos, os hologramas de um apareciam no outro e girar borrava o olho direito |
| `keep` | Devolve à lista de comandos o que o jogo tinha ligado nela |
| `ngx` | A conversa com o driver da NVIDIA |

As DLLs `nvngx_dlss.dll` e `nvngx_dlssd.dll` não vêm com o ModBridge: `configure` recebe as pastas onde procurar. Precisa de uma placa RTX.

Os testes com a placa: `MB_DLSS_PASTA=<pasta das DLLs> cargo test --release -p mb-dlss --test scene -- --include-ignored`.
