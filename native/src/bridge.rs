// Cold path only. Parent keeps the installation lease, DPAPI and registry.
// The pair of inherited streams must be private to the supervised child.
use crate::control::{read, write, Trust};
use rustls::{pki_types::PrivatePkcs8KeyDer, ServerConfig};
use serde_json::{json, Value};
use std::io::{self, Read, Write};
use zeroize::Zeroizing;

fn blob(input: &mut impl Read) -> io::Result<Vec<u8>> {
    let mut size = [0; 2];
    input.read_exact(&mut size)?;
    let n = u16::from_be_bytes(size) as usize;
    if !(1..=8192).contains(&n) {
        return Err(io::ErrorKind::InvalidData.into());
    }
    let mut b = vec![0; n];
    input.read_exact(&mut b)?;
    Ok(b)
}
pub struct Broker(
    Box<dyn FnMut(&Value) -> io::Result<Value> + Send>,
    pub(crate) Option<std::path::PathBuf>,
);
impl Broker {
    pub fn request(&mut self, v: &Value) -> io::Result<()> {
        let response = (self.0)(v)?;
        self.1 = None;
        if response["ok"] != true {
            return Err(io::ErrorKind::PermissionDenied.into());
        }
        // Capture destination comes exclusively from the local supervisor.
        self.1 = response["record"].as_str().map(std::path::PathBuf::from);
        Ok(())
    }
}
pub fn connect(
    mut input: impl Read + Send + 'static,
    mut output: impl Write + Send + 'static,
) -> io::Result<(Trust, ServerConfig)> {
    let anchor = blob(&mut input)?;
    let leaf = blob(&mut input)?;
    let mut key = Zeroizing::new(blob(&mut input)?);
    let config =
        ServerConfig::builder_with_provider(rustls::crypto::ring::default_provider().into())
            .with_safe_default_protocol_versions()
            .map_err(io::Error::other)?
            .with_no_client_auth()
            .with_single_cert(
                vec![leaf.into()],
                PrivatePkcs8KeyDer::from(std::mem::take(&mut *key)).into(),
            )
            .map_err(io::Error::other)?;
    let mut trust = Trust::new(&anchor);
    write(&mut output, &json!({"op":"ready","pin":trust.pin}))?;
    trust.broker = Some(Broker(
        Box::new(move |v| {
            write(&mut output, v)?;
            read(&mut input)
        }),
        None,
    ));
    Ok((trust, config))
}
