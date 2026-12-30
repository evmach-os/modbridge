//! Passa uma fita ([`mb_coop::tape`]) pelo código de agora, sem o jogo: `cargo run -p mb-coop --example fita -- ARQUIVO [PALAVRA]`.
//! Sem palavra, diz o que mudou desde a partida. Com ela, mostra tudo o que a sala fez ou disse com essa palavra (um número, `coop.stray`).

fn main() -> Result<(), String> {
    let mut args = std::env::args().skip(1);
    let file = args.next().ok_or("diga o arquivo da fita")?;
    let text = std::fs::read_to_string(&file).map_err(|e| format!("{file}: {e}"))?;
    let played = mb_coop::tape::play(&text)?;
    if let Some(word) = args.next() {
        for (now, what) in played.all.iter().filter(|(_, w)| w.contains(&word)) {
            println!("{now} {what}");
        }
        return Ok(());
    }
    for c in &played.changes {
        let old = c.gone.iter().map(|w| ('-', w));
        for (sign, what) in old.chain(c.new.iter().map(|w| ('+', w))) {
            println!("{} linha {} {sign} {what}", c.now, c.line);
        }
    }
    println!(
        "{} passos, {} diferentes, {} linhas perdidas, perguntas sem resposta na fita: {:?}",
        played.steps,
        played.changes.len(),
        played.lost,
        played.unknown
    );
    Ok(())
}
