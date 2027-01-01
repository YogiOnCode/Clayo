//! Speech to text with TinyASR, in a process of its own: TinyASR ends its process on an internal
//! error, which must not take Clayo and its sessions along.
//!
//! clayo-tinyasr <language> <threads>. Everything else comes through stdin and goes to stdout, so
//! this opens no file and no connection. Each message is its length in bytes (u32, little endian)
//! and then the bytes. In: the recognizer, the voice detector, then one message of 16 kHz mono
//! f32 samples per recording. Out: an empty message once loaded, then the text of each recording.
//! It ends when stdin closes, so it never outlives Clayo.

use std::io::{self, Read, Write};

/// More than any model or recording Clayo sends.
const MOST: usize = 256 << 20;

fn read(from: &mut impl Read) -> io::Result<Vec<u8>> {
    let mut len = [0; 4];
    from.read_exact(&mut len)?;
    let len = u32::from_le_bytes(len) as usize;
    if len > MOST {
        return Err(io::Error::other("message too long"));
    }
    let mut bytes = vec![0; len];
    from.read_exact(&mut bytes)?;
    Ok(bytes)
}

fn write(to: &mut impl Write, bytes: &[u8]) -> io::Result<()> {
    to.write_all(&(bytes.len() as u32).to_le_bytes())?;
    to.write_all(bytes)?;
    to.flush()
}

fn main() -> Result<(), Box<dyn std::error::Error>> {
    let args: Vec<String> = std::env::args().collect();
    let [_, lang, threads] = args.as_slice() else {
        return Err("usage: clayo-tinyasr <language> <threads>".into());
    };
    let (mut from, mut to) = (io::stdin().lock(), io::stdout().lock());

    let mut models = {
        let (asr, vad) = (read(&mut from)?, read(&mut from)?);
        tinyasr::Models::load(tinyasr::Files { asr: &asr, vad: &vad })?
    };
    models.set_threads(threads.parse()?);
    tinyasr::Transcription::new(&models, lang, tinyasr::DEFAULT_BEAM)?; // does it know the language?
    write(&mut to, &[])?;

    loop {
        let bytes = match read(&mut from) {
            Ok(bytes) => bytes,
            Err(e) if e.kind() == io::ErrorKind::UnexpectedEof => return Ok(()),
            Err(e) => return Err(e.into()),
        };
        let pcm: Vec<f32> = bytes.chunks_exact(4).map(|b| f32::from_le_bytes([b[0], b[1], b[2], b[3]])).collect();

        let mut take = tinyasr::Transcription::new(&models, lang, tinyasr::DEFAULT_BEAM)?;
        take.push(&pcm);
        take.finish();
        let mut text = String::new();
        for word in take.flatten() {
            if !word.join && !text.is_empty() {
                text.push(' ');
            }
            text.push_str(&word.text);
        }
        write(&mut to, text.as_bytes())?;
    }
}
