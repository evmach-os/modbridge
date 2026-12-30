# Resident Evil 4 remake: onde o trabalho parou (30/12, 16:40)

Para continuar em qualquer computador. O plano inteiro está em [PLANO-UNIFICADO.md](PLANO-UNIFICADO.md); as regras, no [AGENTS.md](../../AGENTS.md) (7 e 8). A segunda pessoa
dos testes é sempre simulada: duas pessoas de verdade ainda não jogaram.

## Visto no jogo nas últimas aberturas (não repetir, a não ser que o código mude)

- Os dois no 1_1; ninguém some com quem hospeda caído; onda nova, Dr. Salvador e sino com quem hospeda caído.
- O amigo abre a porta da Insígnia com a pessoa parada; o aviso "O lugar não carregou" aparece uma vez só.
- Guarda com a faca e facada: o corpo do amigo acompanha. A mão ainda fica de 15 a 30 cm fora em alguns momentos; não segura a versão.
- VR: capítulo 16 e o rosto do Luis nos dois olhos.
- Quem cai e volta à vida.

## Falta no co-op

1. Pular a janela. Falhou várias vezes pelo roteiro: antes de tentar de novo, ler no código que gatilho ela usa.
2. Aldeões atrás do amigo no telhado.
3. Inimigo à espera (armário) saindo nos dois jogos: a parte comum está em `mb-coop` (`wake`); **falta escrever a do RE4**.
4. Inimigo que sobra some, e o que falta nasce no lugar certo. Troca recomendada: em vez de desligar chaves, `CharacterSpawnParam.invalidateSpawn(true)` tira pelo caminho do
   próprio jogo, sem matar, e `false` devolve. Devolver todos antes de salvar e ao fim da sala; nunca chefe nem quem está em cena. Há um rascunho sem teste fora do repositório.
5. Morte sem golpe registrado chegar ao outro jogo. A abertura que falhou usou uma sala velha, então não vale. Brecha lida no código: cair entre a última leitura e a ligação.
6. Chute, golpe no chão, golpe final e esquiva.
7. Quem tem save adiante voltar ao capítulo do amigo.

## Falta no VR

De 218 itens: 17 provados, 32 vistos antes, 1 errado, 168 sem prova. A regra das câmeras 3, 4 e 5, metralhadora, canhão, lasers e binóculo está escrita e testada, sem ter sido
vista. Defeito achado: trocar para o DLSS do mod em Quality com o jogo aberto deixa a imagem em Performance até o próximo carregamento.

## Falta para a v0.10.0

- Conferir a compilação e os testes inteiros deste ramo: **ainda não foi feito** depois do envio.
- Mover os conectores para o repositório deles, PR, `main`, publicar, instalar de verdade e só então a tag.
