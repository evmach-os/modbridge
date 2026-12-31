//! A hora do computador da pessoa, para os nomes dos arquivos e para as linhas do registro.

/// Quanto somar à hora universal, em ms.
pub fn offset_ms() -> i64 {
    #[cfg(windows)]
    {
        use windows::Win32::System::SystemInformation::{GetLocalTime, GetSystemTime};
        // SAFETY: só leituras.
        let (here, there) = unsafe { (GetLocalTime(), GetSystemTime()) };
        let minutes = |t: windows::Win32::Foundation::SYSTEMTIME| {
            let day = days(t.wYear.into(), t.wMonth.into(), t.wDay.into());
            (day * 24 + i64::from(t.wHour)) * 60 + i64::from(t.wMinute)
        };
        // Entre uma leitura e outra o minuto pode virar: todo fuso é múltiplo de 15.
        let apart = minutes(here) - minutes(there);
        (apart as f64 / 15.0).round() as i64 * 15 * 60_000
    }
    #[cfg(not(windows))]
    0
}

/// Dias desde 1970.
fn days(year: i64, month: i64, day: i64) -> i64 {
    let year = year - i64::from(month <= 2);
    let era = year.div_euclid(400);
    let of_era = year.rem_euclid(400);
    let of_year = (153 * ((month + 9) % 12) + 2) / 5 + day - 1;
    era * 146_097 + of_era * 365 + of_era / 4 - of_era / 100 + of_year - 719_468
}

/// `AAAA-MM-DD` de um dia desde 1970.
fn date(days: i64) -> String {
    let days = days + 719_468;
    let era = days.div_euclid(146_097);
    let of_era = days.rem_euclid(146_097);
    let year = (of_era - of_era / 1460 + of_era / 36_524 - of_era / 146_096) / 365;
    let of_year = of_era - (365 * year + year / 4 - year / 100);
    let shifted = (5 * of_year + 2) / 153;
    let day = of_year - (153 * shifted + 2) / 5 + 1;
    let month = (shifted + 2) % 12 + 1;
    let year = year + era * 400 + i64::from(month <= 2);
    format!("{year:04}-{month:02}-{day:02}")
}

const DAY: i64 = 86_400_000;

/// O dia de um instante (Unix, em ms), com a diferença de [`offset_ms`].
pub fn day(unix_ms: i64, offset: i64) -> String {
    date((unix_ms + offset).div_euclid(DAY))
}

/// `AAAA-MM-DD HH:MM:SS.mmm`.
pub fn moment(unix_ms: i64, offset: i64) -> String {
    let ms = (unix_ms + offset).rem_euclid(DAY);
    let (s, ms) = (ms / 1000, ms % 1000);
    let [h, m, s] = [s / 3600, s / 60 % 60, s % 60];
    format!("{} {h:02}:{m:02}:{s:02}.{ms:03}", day(unix_ms, offset))
}

/// Quantos dias entre duas datas `AAAA-MM-DD`. `None` = uma delas não é uma data.
pub fn days_between(from: &str, to: &str) -> Option<i64> {
    let read = |text: &str| {
        let parts: Vec<_> = text.split('-').map(|p| p.parse::<i64>().ok()).collect();
        match parts[..] {
            [Some(y), Some(m @ 1..=12), Some(d @ 1..=31)] if text.len() == 10 => {
                Some(days(y, m, d))
            }
            _ => None,
        }
    };
    Some(read(to)? - read(from)?)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn dates_and_hours() {
        assert_eq!(moment(0, 0), "1970-01-01 00:00:00.000");
        assert_eq!(moment(951_782_400_123, 0), "2000-02-29 00:00:00.123");
        assert_eq!(day(1_893_456_000_000, -3 * 3_600_000), "2029-12-31");
        for n in [-1, 0, 58, 59, 60, 11_016, 19_722, 22_280] {
            let text = date(n);
            assert_eq!(days_between("1970-01-01", &text), Some(n), "{text}");
        }
        assert_eq!(days_between("2030-01-01", "ontem"), None);
        assert_eq!(offset_ms() % 900_000, 0);
    }
}
