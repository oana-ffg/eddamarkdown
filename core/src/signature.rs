//! Signatures of update files. macOS has its own updater for this.
use ed25519_compact::{PublicKey, Signature};

/// Whether the owner of the key signed exactly these bytes.
pub fn is_signed(data: &[u8], signature: &[u8; 64], key: &[u8; 32]) -> bool {
    PublicKey::new(*key)
        .verify(data, &Signature::new(*signature))
        .is_ok()
}

#[cfg(test)]
mod tests {
    use super::*;
    use ed25519_compact::{KeyPair, Seed};

    #[test]
    fn accepts_only_what_the_key_signed() {
        let (ours, other) = (
            KeyPair::from_seed(Seed::new([1; 32])),
            KeyPair::from_seed(Seed::new([2; 32])),
        );
        let signature = *ours.sk.sign(b"data", None);
        assert!(is_signed(b"data", &signature, &ours.pk));
        assert!(!is_signed(b"Data", &signature, &ours.pk));
        assert!(!is_signed(b"data", &signature, &other.pk));
        assert!(!is_signed(b"data", &[0; 64], &ours.pk));
    }

    /// The first example in RFC 8032, which other tools follow as well.
    #[test]
    fn follows_the_standard() {
        let bytes = |hex: &str| -> Vec<u8> {
            (0..hex.len())
                .step_by(2)
                .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
                .collect()
        };
        let key = bytes("d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a");
        let signature = bytes(concat!(
            "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e06522490155",
            "5fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b"
        ));
        let (key, signature) = (key.try_into().unwrap(), signature.try_into().unwrap());
        assert!(is_signed(b"", &signature, &key));
    }
}
