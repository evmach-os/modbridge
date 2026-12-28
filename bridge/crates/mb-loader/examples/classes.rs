//! Mostra onde estão as tabelas de algumas classes num executável do disco: `classes ARQUIVO CLASSE…`.

use mb_loader::classes::Image;

fn main() {
    let mut args = std::env::args().skip(1);
    let path = args.next().expect("diga o executável");
    let file = std::fs::read(&path).expect("ler o executável");
    let image = Image::from_file(&file).expect("executável de 64 bits");
    println!("base {:#x}, {} bytes", image.base, image.bytes.len());
    for class in args {
        println!("{class}: {:#x?}", image.tables(&class));
    }
}
