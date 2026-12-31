# Íris e Kael no Cyberpunk 2077

O gerador dos dois modelos: corpo esbelto, roupa de Night City e luzes finas. É uma variação de `../authoring`, separada para não mudar
os personagens do Skyrim; `face.py` e `shaders.py` são os de lá.

```powershell
$saida = "..\..\..\..\modbridge-conectores\conectores\cyberpunk2077\dist\pessoas"
blender -b --python make_avatar.py -- --spec iris --out "$saida\iris.glb"
blender -b --python make_avatar.py -- --spec kael_cidade --out "$saida\kael.glb"
```

Os `.glb` não vão ao repositório; o `tools/publish.ps1` os põe no pacote, junto com o `mb-archive`. O arquivo que o jogo lê é montado no
computador de quem joga, porque usa partes do corpo do próprio jogo. Como ele funciona: `modbridge-conectores/conectores/cyberpunk2077/docs/rtti-notes.md`, §14.
