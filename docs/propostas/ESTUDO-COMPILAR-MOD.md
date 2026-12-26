# Estudo: compilar o projeto e virar um mod para compartilhar

> **Virou plano:** [PLANO-EVOLUCAO-2-EXECUCAO.md](PLANO-EVOLUCAO-2-EXECUCAO.md), que vale mais que este estudo onde os dois diferirem.
>
> 23/12/2026. **Só estudo; nada foi implementado.** A ideia: "já deixei do jeito que quero", clicar em **Compilar** e mandar **um
> arquivo** para os amigos, sem eles precisarem do Studio.

## 1. Resposta

**Dá, com uma ressalva:** o arquivo pode ser um só e o amigo não vê o ModBridge, mas **o projeto continua rodando num programa ao lado
do jogo**, que abre e fecha junto com ele. Virar um mod "puro", todo dentro do jogo, não compensa (§3).

| | Hoje | Compilado (estimativa) |
| --- | --- | --- |
| O que o amigo baixa | `ModBridge.exe`, **417 MB**, mais o seu projeto | **cerca de 60 MB** no Minecraft; no Skyrim, mais o avatar |
| O que ele abre | Studio, projeto, Rodar | Só o jogo |
| Vê ou edita o código | Sim | Não |

**A IA é a exceção.** O motor-llm e o modelo não cabem num mod: o modelo sozinho tem alguns GB. Mod sem IA funciona só com o arquivo. Mod
com IA precisa do motor instalado, de um provedor online com a chave **do amigo**, ou roda no modo sem IA.

## 2. Por que não é só "gerar um .jar"

O mod instalado no jogo é uma API fina. Quem pensa é o seu projeto, em C#, fora do jogo:

```
 jogo + mod fino  ↔  bridge  ↔  host + seu projeto (C#)  ↔  motor-llm (só com IA)
```

O Minecraft roda Java e o Skyrim roda C++. Nenhum dos dois executa C# sozinho. Compilar precisa levar junto quem executa.

## 3. Caminhos

| Caminho | O amigo faz | Prós | Contras | Veredito |
| --- | --- | --- | --- | --- |
| **1. Pacote do projeto** (`.mbmod`) | Instala o ModBridge uma vez e abre o arquivo | Simples; projeto com menos de 1 MB sem avatar | Ainda precisa do ModBridge | **Primeiro passo** |
| **2. Mod com o motor junto** | Põe na pasta de mods e joga | É o que você pediu | ~60 MB; antivírus; só Windows | **Objetivo** |
| **3. Tudo dentro do processo do jogo** | O mesmo | Sem programa ao lado | Um erro do projeto derruba o jogo; caminho diferente para cada jogo | Não compensa |
| **4. Traduzir o C# para Java e C++** | O mesmo | Mod "de verdade" | Reescrever SDK, memória, planos e IA em cada linguagem | Inviável |

Os caminhos 1 e 2 usam a **mesma peça**: o projeto já compilado e empacotado. O 2 acrescenta quem o executa.

## 4. Como ficaria

### No Studio

Botão **Compilar mod** → nome, versão, autor, ícone e jogo → o que vai junto (avatar, opções que o amigo pode mudar) → conferência
→ um arquivo.

### No PC do amigo

- **Minecraft:** um `.jar` na pasta `mods`, com Fabric. Ao abrir o jogo, o mod inicia o programa ao lado e o fecha na saída.
- **Skyrim:** um `.zip` para o gerenciador de mods, porque lá um mod são vários arquivos (plugin, `.esp`, texturas). O amigo precisa do
  SKSE64.
- **Opções:** as que você liberar, numa tela simples ou num arquivo de texto.

### O que muda no código

| Peça | Situação |
| --- | --- |
| Compilar o projeto em DLL | **Já acontece** a cada execução, em memória. Falta guardar e carregar pronta |
| Rodar sem o Studio | **Já existe** o `ModBridge.Host`, em linha de comando. Ele espera um bridge já aberto; falta iniciar e fechar junto |
| Voz e microfone | O serviço está ligado só no Studio. Falta levar ao executor |
| Nativos (como o parceiro) | O código fica na pasta do ModBridge. Precisa ir junto, na versão usada |
| Iniciar pelo mod do jogo | Novo, nos dois jogos |
| Dois mods compilados juntos | Novo e obrigatório: as portas são fixas. **Um executor só** para todos, instalado uma vez e reaproveitado |

Com esse executor compartilhado, o segundo mod que o amigo baixar já pode ser o arquivo pequeno do caminho 1.

## 5. Tamanhos

| Parte | Tamanho | Como sei |
| --- | --- | --- |
| Executor sem o Studio, com o .NET junto, comprimido | **50,1 MB** | Medido: publiquei o `ModBridge.Host` fora do repositório |
| Bridge, compactado | **4,9 MB** | Medido |
| Mod do Minecraft 0.6.1 | **5,5 MB** | Medido |
| Parceiro com IA em código-fonte, compactado | **0,3 MB** | Medido |
| **Soma no Minecraft** | **~61 MB** | Soma |
| Lucy sem o traje, sem compactar | 29 MB | Medido; o Kael também tem 29 MB |

Os 50 MB ainda incluem o compilador de C# e partes do editor, inúteis no PC do amigo. Tirá-los deve reduzir bastante, mas **não medi**.
**O executor de 50,1 MB
abre e conecta no bridge, mas não rodou um projeto:** empacotado assim, o compilador não acha as bibliotecas do .NET. Com o mod já compilado
esse passo deixa de existir, mas o tamanho final só será conhecido quando ele rodar um mod de verdade.

## 6. Cuidados

- **Antivírus.** Um mod que traz e abre um `.exe` se parece com vírus. Precisa de assinatura digital, que é paga, para reduzir avisos.
- **Sites de mods.** A documentação de moderação do CurseForge cita a verificação de ausência de executáveis nos envios. O Nexus analisa
  tudo e segura para revisão o que for suspeito. Não achei regra clara no Modrinth. **Entre amigos não há problema; para publicar,
  o caminho 1 é o mais seguro.** Confirmar as regras completas antes de prometer.
- **Dados pessoais.** Memória da companheira, conversas, chaves, caminhos e nome de usuário **nunca** entram. A conferência mostra a
  lista do que vai.
- **Confiança.** O arquivo roda no PC do amigo com as permissões dele. A tela precisa dizer isso, com autor e versão.
- **"Não ver o código" não é segredo.** DLL de C# pode ser aberta por quem souber. Nunca colocar senha ou chave no projeto.
- **Licença.** Os seus projetos e os exemplos já podem ser distribuídos à vontade. O executor, o bridge e os nativos são AGPL: o pacote
  leva a licença e o link do código. Falta uma permissão explícita para **nativo dentro de mod compilado**, que a Evmach Tecnologia Ltda pode
  acrescentar. Avatares levam os créditos.
- **Atualização do jogo.** O mod compilado para junto com o plugin antigo e precisa ser gerado de novo.
- **Multiplayer do plano (frente F).** Compatível, mas quem abre sala precisa de uma tela; na primeira versão, só com o Studio.

## 7. Recomendação

**Fazer, em duas partes, e depois da 0.7.0.** O autônomo, a voz pelo jogo e o co-op mudam justamente o que seria empacotado; compilar
antes é fazer duas vezes.

1. **0.8, parte 1: pacote `.mbmod`.** Abre com dois cliques em quem tem o ModBridge. Já resolve compartilhar com amigos.
2. **0.8, parte 2: mod completo**, Minecraft primeiro. O Skyrim vem em seguida.

**Teste barato antes de decidir a parte 2:** um `.jar` que abre e fecha o executor com o exemplo `01-Movimentacao`, num PC sem ModBridge
e com o antivírus do Windows ligado. Se passar, o resto é trabalho conhecido. Se o antivírus barrar, paramos no pacote `.mbmod` com um
instalador pequeno.

As decisões estão no §8 do plano.

## 8. Fontes

- Código: `ScriptCompiler.cs`, `ProjectHost.cs`, `ModBridge.Host`, `AudioStudioService.cs`, `ScriptProject.Native.cs`, `tools/publish.ps1`,
  `LICENCA.md`.
- [CurseForge: visão geral da moderação](https://docs.curseforge.com/docs/capabilities/moderation/overview)
- [Nexus Mods: verificação de vírus](https://help.nexusmods.com/article/128-anti-virus-false-positives)
- [Modrinth: regras de conteúdo](https://modrinth.com/legal/rules)

As páginas dos sites foram consultadas por resumo de busca, não lidas por inteiro.
