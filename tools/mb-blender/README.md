# mb-blender — o ModBridge Studio ao vivo no Blender

Add-on (Blender 4.2+, com MPFB2) que recebe as operações do painel "Blender" do Studio e as roda à vista do usuário, com desfazer.
Uso: [docs/STUDIO.md](../../docs/STUDIO.md). Contrato: [docs/STUDIO-CONTRACTS.md §12](../../docs/STUDIO-CONTRACTS.md).

| Arquivo | O que faz |
| --- | --- |
| `iniciar.py` | `blender --python iniciar.py`: liga o add-on só nesta execução (é o que "Abrir o Blender" usa) |
| `mb_blender/server.py` | Servidor em 127.0.0.1, chave por sessão, um cliente por vez |
| `mb_blender/executor.py` | Fila na thread principal, etapas, pausar/parar, pontos de desfazer |
| `mb_blender/ops.py` | As operações |
| `mb_blender/character.py` | Personagem: molde (não desenhado), montagem, malha neutra, roupa, cabelo, materiais |
| `mb_blender/movimento.py` | Passa a animação de um `.glb` para um esqueleto que já existe. **Cópia idêntica** de `motor-llm/recursos/blender/movimento.py`: mude lá e copie |
| `mb_blender/view.py` | Enquadramento e captura |
| `mb_blender/exportar.py` | `.glb` num segundo Blender sem janela, sobre uma cópia da cena |
| `mb_blender/exportar_objeto.py` | o mesmo para objetos soltos (viram item no Skyrim) |

`importar_malha` com `gerada: true` recebe os `.glb` do gerador 3D do motor-llm: um objeto só, no tamanho pedido, com a origem na base, a
cor por vértice como material e, se houver osso, preso a ele. A malha não ganha esqueleto: é para objetos e adereços.

`aplicar_movimento` recebe o `movimento.glb` que o motor-llm extrai de um vídeo e cria uma ação nova na armadura pedida (ou na selecionada),
seja um personagem daqui ou não. A pose de descanso e as ações que já existiam não mudam. `listar_animacoes`, `tocar_animacao`,
`parar_animacao` e `apagar_animacao` só mexem nas ações criadas por ela. O `.glb` do personagem sai igual com ou sem animação.

Reaproveita a autoria de `tools/mb-avatar/authoring`. O corpo nunca aparece sem roupa e todo personagem é adulto; os testes conferem
isso pela malha, etapa por etapa, sem gerar imagem.

```powershell
python -m unittest tests.test_server                                                   # sem o Blender
blender -b --python-exit-code 3 --python tests/blender_vestido.py                      # com o Blender e o MPFB2
blender -b --python-exit-code 3 --python tests/blender_malha.py                        # malha gerada: escala, origem, osso
blender -b --python-exit-code 3 --python tests/blender_objeto.py                       # objeto solto: exportar e guardar a cena
blender -b --python-exit-code 3 --python tests/blender_acessorios.py                   # acessórios: encaixe em corpos diferentes
blender -b --python-exit-code 3 --python tests/blender_movimento.py -- <pasta>         # movimento de vídeo: aplicar, apagar, exportar igual
blender -b --python-exit-code 3 --python tests/blender_lucy.py                         # base Lucy: rosto, exportar e reabrir a cena
```

Licença do add-on: GPL-3.0-or-later (exigência da API do Blender).
