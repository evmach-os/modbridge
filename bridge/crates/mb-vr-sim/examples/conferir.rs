//! Confere se cada imagem foi mostrada com a pose em que foi feita: com a pose certa, o mundo fica parado enquanto a
//! cabeça gira. Uso: `conferir PASTA`, com as imagens gravadas com a cabeça balançando e o personagem parado.
//!
//! Para cada par de imagens seguidas, leva a primeira para a pose da segunda e procura o giro que ainda falta.
#![cfg(windows)]

use std::path::Path;

use mb_vr::math::{Quat, Vec3};

struct Shot {
    n: u32,
    at: f64,
    turn: Quat,
    /// Tangentes: esquerda, direita, cima, baixo.
    fov: [f32; 4],
    size: (usize, usize),
    grey: Vec<f32>,
}

fn load(dir: &Path, line: &str) -> Option<Shot> {
    let v: Vec<f64> = line.split(';').filter_map(|x| x.parse().ok()).collect();
    if v.len() < 14 {
        return None;
    }
    let f = |i: usize| v[i] as f32;
    let file = std::fs::File::open(dir.join(format!("{:04}-imagem-e.png", v[0] as u32))).ok()?;
    let mut reader = png::Decoder::new(std::io::BufReader::new(file))
        .read_info()
        .ok()?;
    let mut data = vec![0; reader.output_buffer_size()?];
    let info = reader.next_frame(&mut data).ok()?;
    Some(Shot {
        n: v[0] as u32,
        at: v[1],
        turn: Quat::new(f(6), f(7), f(8), f(9)),
        fov: [f(10), f(11), f(12), f(13)].map(|d| d.to_radians().tan()),
        size: (info.width as usize, info.height as usize),
        grey: data
            .chunks_exact(info.color_type.samples())
            .map(|p| (p[0] as f32 + p[1] as f32 + p[2] as f32) / 3.0)
            .collect(),
    })
}

impl Shot {
    fn sample(&self, ray: Vec3) -> Option<f32> {
        let [l, r, u, d] = self.fov;
        let (h, v) = (ray.z < 0.0).then(|| (ray.x / -ray.z, ray.y / -ray.z))?;
        let x = (h - l) / (r - l) * self.size.0 as f32 - 0.5;
        let y = (v - u) / (d - u) * self.size.1 as f32 - 0.5;
        let (w, t) = self.size;
        if x < 0.0 || y < 0.0 || x >= (w - 1) as f32 || y >= (t - 1) as f32 {
            return None;
        }
        let (i, j, a, b) = (x as usize, y as usize, x.fract(), y.fract());
        let p = |i: usize, j: usize| self.grey[j * w + i];
        let top = p(i, j) * (1.0 - a) + p(i + 1, j) * a;
        let low = p(i, j + 1) * (1.0 - a) + p(i + 1, j + 1) * a;
        Some(top * (1.0 - b) + low * b)
    }

    /// Diferença média entre as duas imagens se `before` estivesse girada mais `extra` graus.
    fn difference(&self, before: &Shot, extra: f32) -> f32 {
        let [l, r, u, d] = self.fov;
        let back = (before.turn * Quat::from_yaw(extra.to_radians())).conjugate() * self.turn;
        let (mut sum, mut count) = (0.0, 0);
        // Só o miolo: o HUD fica nas bordas e gira com a cabeça.
        for j in 0..110 {
            let v = u + (d - u) * (0.28 + 0.27 * j as f32 / 110.0);
            for i in 0..220 {
                let h = l + (r - l) * (0.22 + 0.45 * i as f32 / 220.0);
                let ray = Vec3::new(h, v, -1.0);
                let (Some(a), Some(b)) = (self.sample(ray), before.sample(back.rotate(ray))) else {
                    continue;
                };
                sum += (a - b).abs().min(60.0);
                count += 1;
            }
        }
        if count > 5000 {
            sum / count as f32
        } else {
            f32::MAX
        }
    }
}

fn main() {
    let dir = std::env::args().nth(1).expect("uso: conferir PASTA");
    let dir = Path::new(&dir);
    let text = std::fs::read_to_string(dir.join("quadros.csv")).expect("sem quadros.csv");
    let mut shots: Vec<Shot> = text.lines().filter_map(|l| load(dir, l)).collect();
    shots.sort_by_key(|s| s.n);
    println!("quadros   giro entre eles   velocidade   erro da pose");
    let mut worst = 0.0f32;
    for pair in shots.windows(2) {
        let (a, b) = (&pair[0], &pair[1]);
        let turned = (b.turn.heading() - a.turn.heading()).to_degrees();
        let speed = turned / (b.at - a.at) as f32;
        let best = |centre: f32, half: i32, step: f32| {
            (-half..=half)
                .map(|i| centre + i as f32 * step)
                .min_by(|x, y| b.difference(a, *x).total_cmp(&b.difference(a, *y)))
                .unwrap()
        };
        let error = best(best(0.0, 40, 0.1), 10, 0.01);
        worst = worst.max(error.abs());
        println!(
            "{:04}-{:04}   {turned:+8.3}°   {speed:+8.1}°/s   {error:+.2}°",
            a.n, b.n
        );
    }
    println!("maior erro: {worst:.2}°");
}
