//! Conversões e leitura de [`Value`], o valor dinâmico usado em `extra` e `data`.

use std::collections::HashMap;

use crate::v1::value::Kind;
use crate::v1::{Value, ValueList, ValueMap, Vec3};

impl Value {
    /// Valor booleano.
    pub fn bool(v: bool) -> Self {
        Value {
            kind: Some(Kind::BoolValue(v)),
        }
    }

    /// Valor inteiro.
    pub fn int(v: i64) -> Self {
        Value {
            kind: Some(Kind::IntValue(v)),
        }
    }

    /// Valor real.
    pub fn double(v: f64) -> Self {
        Value {
            kind: Some(Kind::DoubleValue(v)),
        }
    }

    /// Valor texto.
    pub fn string(v: impl Into<String>) -> Self {
        Value {
            kind: Some(Kind::StringValue(v.into())),
        }
    }

    /// Valor binário.
    pub fn bytes(v: impl Into<Vec<u8>>) -> Self {
        Value {
            kind: Some(Kind::BytesValue(v.into())),
        }
    }

    /// Valor vetor.
    pub fn vec3(v: Vec3) -> Self {
        Value {
            kind: Some(Kind::Vec3Value(v)),
        }
    }

    /// Lista de valores.
    pub fn list<I, V>(values: I) -> Self
    where
        I: IntoIterator<Item = V>,
        V: Into<Value>,
    {
        Value {
            kind: Some(Kind::ListValue(ValueList {
                values: values.into_iter().map(Into::into).collect(),
            })),
        }
    }

    /// Mapa de valores.
    pub fn map(fields: HashMap<String, Value>) -> Self {
        Value {
            kind: Some(Kind::MapValue(ValueMap { fields })),
        }
    }

    /// Lê como booleano.
    pub fn as_bool(&self) -> Option<bool> {
        match &self.kind {
            Some(Kind::BoolValue(v)) => Some(*v),
            _ => None,
        }
    }

    /// Lê como inteiro (aceita `double` sem parte fracionária).
    pub fn as_i64(&self) -> Option<i64> {
        match &self.kind {
            Some(Kind::IntValue(v)) => Some(*v),
            Some(Kind::DoubleValue(v)) if v.fract() == 0.0 && v.is_finite() => Some(*v as i64),
            _ => None,
        }
    }

    /// Lê como real (aceita inteiro).
    pub fn as_f64(&self) -> Option<f64> {
        match &self.kind {
            Some(Kind::DoubleValue(v)) => Some(*v),
            Some(Kind::IntValue(v)) => Some(*v as f64),
            _ => None,
        }
    }

    /// Lê como texto.
    pub fn as_str(&self) -> Option<&str> {
        match &self.kind {
            Some(Kind::StringValue(v)) => Some(v.as_str()),
            _ => None,
        }
    }

    /// Lê como vetor.
    pub fn as_vec3(&self) -> Option<&Vec3> {
        match &self.kind {
            Some(Kind::Vec3Value(v)) => Some(v),
            _ => None,
        }
    }

    /// Lê como lista.
    pub fn as_list(&self) -> Option<&[Value]> {
        match &self.kind {
            Some(Kind::ListValue(v)) => Some(v.values.as_slice()),
            _ => None,
        }
    }

    /// Lê como mapa.
    pub fn as_map(&self) -> Option<&HashMap<String, Value>> {
        match &self.kind {
            Some(Kind::MapValue(v)) => Some(&v.fields),
            _ => None,
        }
    }
}

impl From<bool> for Value {
    fn from(v: bool) -> Self {
        Value::bool(v)
    }
}

impl From<i64> for Value {
    fn from(v: i64) -> Self {
        Value::int(v)
    }
}

impl From<i32> for Value {
    fn from(v: i32) -> Self {
        Value::int(i64::from(v))
    }
}

impl From<u32> for Value {
    fn from(v: u32) -> Self {
        Value::int(i64::from(v))
    }
}

impl From<u64> for Value {
    fn from(v: u64) -> Self {
        Value::int(i64::try_from(v).unwrap_or(i64::MAX))
    }
}

impl From<usize> for Value {
    fn from(v: usize) -> Self {
        Value::int(i64::try_from(v).unwrap_or(i64::MAX))
    }
}

impl From<f64> for Value {
    fn from(v: f64) -> Self {
        Value::double(v)
    }
}

impl From<f32> for Value {
    fn from(v: f32) -> Self {
        Value::double(f64::from(v))
    }
}

impl From<&str> for Value {
    fn from(v: &str) -> Self {
        Value::string(v)
    }
}

impl From<String> for Value {
    fn from(v: String) -> Self {
        Value::string(v)
    }
}

impl From<&String> for Value {
    fn from(v: &String) -> Self {
        Value::string(v.clone())
    }
}

impl From<Vec3> for Value {
    fn from(v: Vec3) -> Self {
        Value::vec3(v)
    }
}

impl From<Vec<Value>> for Value {
    fn from(values: Vec<Value>) -> Self {
        Value {
            kind: Some(Kind::ListValue(ValueList { values })),
        }
    }
}

impl From<Vec<String>> for Value {
    fn from(values: Vec<String>) -> Self {
        Value::list(values)
    }
}

impl From<HashMap<String, Value>> for Value {
    fn from(fields: HashMap<String, Value>) -> Self {
        Value::map(fields)
    }
}

/// Monta um mapa `data`/`extra` a partir de pares chave/valor.
///
/// ```ignore
/// let d = mb_proto::data([("game", "mock"), ("reason", "link conectado")]);
/// ```
pub fn data<I, K, V>(pairs: I) -> HashMap<String, Value>
where
    I: IntoIterator<Item = (K, V)>,
    K: Into<String>,
    V: Into<Value>,
{
    pairs
        .into_iter()
        .map(|(k, v)| (k.into(), v.into()))
        .collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn conversions_roundtrip() {
        assert_eq!(Value::from(true).as_bool(), Some(true));
        assert_eq!(Value::from(42i64).as_i64(), Some(42));
        assert_eq!(Value::from(42i32).as_f64(), Some(42.0));
        assert_eq!(Value::from(2.5f64).as_f64(), Some(2.5));
        assert_eq!(Value::from(3.0f64).as_i64(), Some(3));
        assert_eq!(Value::from("abc").as_str(), Some("abc"));
        assert_eq!(Value::from("abc").as_bool(), None);
        let v = Value::from(Vec3::new(1.0, 2.0, 3.0));
        assert_eq!(v.as_vec3().map(|v| v.y), Some(2.0));
        let l = Value::list(["a", "b"]);
        assert_eq!(l.as_list().map(<[Value]>::len), Some(2));
    }

    #[test]
    fn data_builds_map() {
        let d = data([("game", "mock"), ("reason", "x")]);
        assert_eq!(d.get("game").and_then(Value::as_str), Some("mock"));
        assert_eq!(d.len(), 2);
    }
}
