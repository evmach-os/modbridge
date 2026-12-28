# 02 — Meus gestos no VR

Muda os gestos das mãos no Cyberpunk, sem mexer no mod:

| O que | Como fica |
| --- | --- |
| Desliga `draw` | A mão vazia nos quadris e nos ombros não saca mais. Guardar ali continua valendo |
| Troca `other_fist` | As duas mãos fechadas e o botão de baixo da mão sem arma, por meio segundo, mostram os punhos ou o implante de braço, e não o lança-projéteis |
| Cria `cinto` | Fechar a mão na frente da barriga saca a última arma |
| Cria `costas` | Fechar a mão nas costas avisa o projeto, que faz a mão vibrar (`Eventos/vr.rule/OnRule.cs`) |

- `Principal/MyGestures.cs`: a lista de regras. Edite e salve: valem na hora.
- Apague ou pare o projeto, e voltam os gestos de sempre.

## Trocar pelos seus

| Gesto do jogo | O que faz | Aceita |
| --- | --- | --- |
| `draw` · `holster` | saca · guarda, nos quadris e ombros | outra ação, `none` ou evento |
| `throw` | granada, do peito | idem |
| `heal` | injetor, do peito ao pescoço | idem |
| `reload` | carregador, do outro quadril à arma | idem |
| `swing` · `bash` | golpe com lâmina ou punho · com a arma de fogo | idem |
| `fist` · `other_fist` | punhos e implantes · lança-projéteis | idem |
| `drop` | larga a arma no chão (desligado por padrão no `vr.toml`) | idem |
| `scan` · `guard` · `support` | mão na têmpora · lâmina atravessada · as duas mãos na arma | **só `none`**: duram enquanto a mão está ali |

Ações: `weapon.draw`, `weapon.holster`, `weapon.reload`, `weapon.drop`, `grenade.throw`, `heal`, `melee.attack`, `melee.quick`,
`arms.toggle`, `launcher.toggle`, `weapon.next`, `phone.open`, `vehicle.call`, `radio.toggle`, `map.open`, `notice.open`. A que não cabe na hora não faz nada, como recarregar sem arma de fogo na mão.

Num lugar com regra de gatilho, o gatilho é da regra enquanto a mão estiver ali: ele não atira. Fora dali, atira como sempre. Em menus,
cenas, veículos ou carregando alguém, nenhuma regra vale.

## Em Lua e TypeScript

```lua
ctx.session.vr.setRules({
  { gesture = "draw", action = "none" },
  { gesture = "other_fist", action = "arms.toggle" },
  { name = "cinto", at = { x = 0, y = -0.55, z = 0.15 }, radius = 0.12, action = "weapon.draw" },
})
```

```ts
await ctx.session.vr.setRules([
  { gesture: "draw", action: "none" },
  { gesture: "other_fist", action: "arms.toggle" },
  { name: "cinto", at: { x: 0, y: -0.55, z: 0.15 }, radius: 0.12, action: "weapon.draw" },
]);
```

O projeto inteiro nas duas linguagens, com o evento: `linguagens/13-RegrasNoVr-*`.

## Como rodar

- **Cyberpunk 2077 (2.51):** com o VR ligado, a pé, na sessão `cyberpunk-1`.
- **Mock:** compila e avisa que os gestos são do Cyberpunk; `geral/10-RegrasNoVr` funciona lá.

Compatível com outros jogos: não (os nomes dos gestos e das ações são do Cyberpunk; a lista de cada jogo sai no log)
