// Control-plane allocations are confined to the TLS owner.
use crate::{receiver::Receiver, Auth};
use base64::{
    engine::general_purpose::{STANDARD, URL_SAFE_NO_PAD as URL},
    Engine,
};
use hmac::Mac;
use rustls::{ServerConnection, StreamOwned};
use serde_json::{json, Value};
use sha2::{Digest, Sha256};
use std::{
    io::{self, Read, Write},
    net::TcpStream,
    time::Instant,
};
use subtle::ConstantTimeEq;

pub type Tls = StreamOwned<ServerConnection, TcpStream>;
fn invalid() -> io::Error {
    io::ErrorKind::InvalidData.into()
}
pub fn read(stream: &mut impl Read) -> io::Result<Value> {
    read_at(stream, || ()).map(|(value, _)| value)
}
pub(crate) fn read_at<T>(
    stream: &mut impl Read,
    clock: impl FnOnce() -> T,
) -> io::Result<(Value, T)> {
    let mut size = [0; 2];
    stream.read_exact(&mut size)?;
    let len = u16::from_be_bytes(size) as usize;
    if !(2..=4096).contains(&len) {
        return Err(invalid());
    }
    let mut data = [0; 4096];
    stream.read_exact(&mut data[..len])?;
    let received = clock();
    Ok((serde_json::from_slice(&data[..len])?, received))
}
pub fn write(stream: &mut impl Write, value: &Value) -> io::Result<()> {
    let mut frame = [0u8; 4098];
    let mut payload = io::Cursor::new(&mut frame[2..]);
    serde_json::to_writer(&mut payload, value)?;
    let len = payload.position() as usize;
    frame[..2].copy_from_slice(&(len as u16).to_be_bytes());
    stream.write_all(&frame[..len + 2])?;
    stream.flush()
}
fn random() -> io::Result<[u8; 32]> {
    let mut data = [0; 32];
    getrandom::getrandom(&mut data).map_err(|_| io::ErrorKind::Other)?;
    Ok(data)
}
fn token(v: &Value) -> io::Result<[u8; 32]> {
    let s = v.as_str().ok_or_else(invalid)?;
    if s.len() != 43 {
        return Err(invalid());
    }
    URL.decode(s)
        .map_err(|_| invalid())?
        .try_into()
        .map_err(|_| invalid())
}
pub struct Trust {
    pub(crate) pin: String,
    delegated: bool,
    pub(crate) broker: Option<crate::bridge::Broker>,
    invite: Option<([u8; 32], Instant)>,
    saved: Vec<([u8; 32], [u8; 32])>,
}
pub struct Session<'a> {
    _exclusive: &'a mut Trust,
    pub input: Receiver,
    pub status_key: [u8; 32],
    pub id: u64,
}
impl Session<'_> {
    #[cfg(test)]
    pub(crate) fn fixture(trust: &mut Trust, input: Receiver) -> Session<'_> {
        Session { _exclusive: trust, input, status_key: [0; 32], id: 7 }
    }
    pub fn take_capture(&mut self) -> Option<std::path::PathBuf> {
        self._exclusive.broker.as_mut()?.1.take()
    }
}
impl Drop for Session<'_> {
    fn drop(&mut self) {
        self.input.close();
    }
}
impl Trust {
    pub fn new(cert_der: &[u8]) -> Self {
        Self {
            pin: format!("{:x}", Sha256::digest(cert_der)),
            invite: None,
            broker: None,
            delegated: false,
            saved: Vec::with_capacity(32),
        }
    }
    pub fn fingerprint(&self) -> &str {
        &self.pin
    }
    fn lookup(&self, id: &[u8; 32]) -> Option<[u8; 32]> {
        self.saved
            .iter()
            .find(|(key, _)| bool::from(id.ct_eq(key)))
            .map(|(_, secret)| *secret)
    }
    // Consume only a trusted, already-unprotected v2 record supplied by the
    // installation owner. Never read the live store or persist plaintext.
    pub fn restore(&mut self, record: &Value) -> io::Result<()> {
        let devices = record["Devices"].as_array().ok_or_else(invalid)?;
        if record["Version"] != 2 || devices.len() > 32 {
            return Err(invalid());
        }
        let mut next = Vec::with_capacity(32);
        for item in devices {
            let id = token(&item["Id"])?;
            if next.iter().any(|(k, _)| k == &id) {
                return Err(invalid());
            }
            next.push((id, token(&item["Secret"])?));
        }
        self.invite = None;
        self.saved = next;
        Ok(())
    }
    pub fn delegate_invitations(&mut self) -> io::Result<()> {
        if self.broker.is_none() {
            return Err(invalid());
        }
        self.delegated = true;
        Ok(())
    }
    pub fn invite(&mut self, expires: Instant) -> io::Result<String> {
        let code = random()?;
        self.invite = Some((code, expires));
        Ok(URL.encode(code))
    }
    pub fn authenticate(&mut self, tls: &mut Tls, usb: bool, port: u16) -> io::Result<Session<'_>> {
        let h = read(tls)?;
        let link = if usb { "usb" } else { "wifi" };
        if h["v"] != 1
            || h["recovery"] != 4
            || h["auth"] != 2
            || h["automaticControls"] != 1
            || h.get("link").is_some_and(|v| v != link)
            || usb && h["link"] != "usb"
        {
            return Err(invalid());
        }
        let resume = h["resume"].as_bool().ok_or_else(invalid)?;
        let (device, secret) = if resume {
            let id = token(&h["device"])?;
            let key = self.lookup(&id);
            if key.is_none() && self.broker.is_none() {
                return Err(invalid());
            }
            let nonce = URL.encode(random()?);
            write(
                tls,
                &json!({"type":"challenge","auth":2,"nonce":nonce,"link":link}),
            )?;
            let proof = read(tls)?;
            if proof["type"] != "proof" {
                return Err(invalid());
            }
            token(&proof["proof"])?;
            if let Some(broker) = self.broker.as_mut() {
                broker.request(&json!({"op":"verify","name":h["name"].as_str(),"pin":self.pin,"device":URL.encode(id),"nonce":nonce,"proof":proof["proof"]}))?;
                (id, [0; 32])
            } else {
                let key = key.ok_or_else(invalid)?;
                let mut mac = Auth::new_from_slice(&key).unwrap();
                mac.update(
                    format!(
                        "DriveBench reconnect v2\n{}\n{}\n{}",
                        self.pin,
                        URL.encode(id),
                        nonce
                    )
                    .as_bytes(),
                );
                mac.verify_slice(&token(&proof["proof"])?)
                    .map_err(|_| invalid())?;
                (id, key)
            }
        } else {
            if self.delegated {
                token(&h["token"])?;
            } else {
                let (code, expiry) = self.invite.ok_or_else(invalid)?;
                if Instant::now() >= expiry || !bool::from(code.ct_eq(&token(&h["token"])?)) {
                    return Err(invalid());
                }
            }
            let id = token(&h["enrollDevice"])?;
            let key = token(&h["enrollCredential"])?;
            if let Some(broker) = self.broker.as_mut() {
                broker.request(&json!({"op":"enroll","token":h["token"],"pin":self.pin,"device":URL.encode(id),"secret":URL.encode(key),"name":h["name"].as_str()}))?;
            } else if let Some(existing) = self.lookup(&id) {
                if !bool::from(existing.ct_eq(&key)) {
                    return Err(invalid());
                }
            } else if self.saved.len() >= 32 {
                return Err(invalid());
            }
            (id, key)
        };
        self.invite = None;
        let buttons = h["gameButton"] == 2;
        let digital = buttons && h["digitalButtons"] == 1;
        let id = (u64::from_le_bytes(random()?[..8].try_into().unwrap()) & i64::MAX as u64).max(1);
        let input = random()?;
        let status_key = random()?;
        let receiver = Receiver::new(id, &input, if buttons { 4 } else { 1 }, digital);
        let credential = if resume {
            String::new()
        } else {
            URL.encode(secret)
        };
        write(
            tls,
            &json!({"type":"welcome","v":1,"session":id,"inputPort":port,"inputKey":STANDARD.encode(input),"statusKey":STANDARD.encode(status_key),"credential":credential,"auth":2,"device":URL.encode(device),"receiverVersion":"0.4.0","link":link,"recovery":4,"sourceHoldUs":200000,"recoveryWindowUs":1000000,"recoveryPolicy":"fresh-progress-v1","inputBytes":if buttons{96}else{88},"gameButton":if buttons{2}else{0},"digitalButtons":digital as u8,"digitalInputBytes":if digital{180}else{0},"automaticControls":1,"posture":if h["posture"]==1{1}else{0},"statusBytes":80,"inputHz":60,"movementRateHints":buttons as u8,"movementRateMax":if buttons{500}else{0},"uiMaxUs":50000,"sensorMaxUs":50000}),
        )?;
        if self.broker.is_none() && self.lookup(&device).is_none() {
            self.saved.push((device, secret));
        }
        Ok(Session {
            _exclusive: self,
            input: receiver,
            status_key,
            id,
        })
    }
}

use crate::receiver::{Event, Mode};
#[derive(Default)]
pub struct Commands {
    last: u64,
}
#[derive(Clone, Copy, Default)]
pub struct Backend {
    pub real: bool,
    pub ready: bool,
    pub verified_neutral: bool,
}
impl Commands {
    pub fn reply(
        &mut self,
        r: &mut Receiver,
        pc1: i64,
        now: i64,
        v: &Value,
        host: Backend,
    ) -> io::Result<Event> {
        self.decide(r, pc1, now, now, v, host)
    }
    pub(crate) fn decide(
        &mut self,
        r: &mut Receiver,
        pc1: i64,
        received: i64,
        now: i64,
        v: &Value,
        host: Backend,
    ) -> io::Result<Event> {
        let number = |name: &str| v[name].as_i64().ok_or_else(invalid);
        let request = v["request"].as_u64().ok_or_else(invalid)?;
        let mut event = r.poll(now);
        if r.mode() == Mode::Closed {
            return Ok(event);
        }
        r.sync(pc1, number("phone2")?, number("phone3")?, received);
        if r.mode() == Mode::Closed {
            return Ok(Event::Neutral);
        }
        if request > self.last {
            self.last = request;
            match v["command"].as_str() {
                Some("stop") => event = r.stop(now),
                Some("posture-stop") => {
                    event = r.pause_pose(now, host.ready && v["epoch"] == r.epoch())
                }
                Some("posture-arm") => r.resume_pose(
                    now,
                    host.ready && host.verified_neutral && v["epoch"] == r.epoch(),
                ),
                Some("suspend") => {
                    if r.mode() == Mode::Driving {
                        event = r.suspend(now)
                    }
                }
                Some("arm") => {
                    if v["epoch"] == r.epoch() && host.ready && host.verified_neutral {
                        r.arm(now, v["gyro"].as_bool().ok_or_else(invalid)?, true);
                    }
                }
                Some("none") => {}
                _ => return Err(invalid()),
            }
        }
        Ok(event)
    }
    pub fn ack(&self, r: &Receiver, now: i64, host: Backend) -> Value {
        self.snapshot(r, now, host).json()
    }
    pub(crate) fn snapshot(&self, r: &Receiver, now: i64, host: Backend) -> Ack {
        Ack {
            mode: r.mode(),
            epoch: r.epoch(),
            recoveries: r.recoveries,
            posture: r.posture,
            sync: r.synced(now),
            host,
            command: self.last,
        }
    }
}

// Capture scalars under the admission gate. Allocate JSON only after release.
pub(crate) struct Ack {
    mode: Mode,
    epoch: u32,
    recoveries: u32,
    posture: bool,
    sync: bool,
    host: Backend,
    command: u64,
}
impl Ack {
    pub(crate) fn json(self) -> Value {
        let mode = self.mode;
        json!({
            "type":"ack","epoch":self.epoch,"armed":mode==Mode::Driving,
            "recovering":mode==Mode::Recovering, "recoveries":self.recoveries,
            "postureSuspended":self.posture,"sync":self.sync,
            "ready":mode!=Mode::Closed && self.host.ready && (mode==Mode::Driving || self.host.verified_neutral),
            "real":self.host.real,"command":self.command,"terminal":mode==Mode::Closed,"closeCause":null,
            "reason":match mode{
                Mode::Driving=>"Driving",Mode::Recovering=>"Recovering",
                Mode::Waiting=>"Preparing controls",Mode::Closed=>"Disconnected"
            }
        })
    }
}
pub struct Feedback {
    mac: Auth,
    id: u64,
    sequence: u64,
}
impl Feedback {
    pub fn new(session: &Session<'_>) -> Self {
        Self {
            mac: Auth::new_from_slice(&session.status_key).unwrap(),
            id: session.id,
            sequence: 0,
        }
    }
    pub fn encode(
        &mut self,
        flags: u16,
        echo: u64,
        sent: i64,
        received: i64,
        now: i64,
        applied: u64,
    ) -> Option<[u8; 80]> {
        let mut b = [0; 80];
        b[..6].copy_from_slice(b"DRC1\x01\x02");
        b[6..8].copy_from_slice(&flags.to_le_bytes());
        self.sequence = self.sequence.checked_add(1)?;
        for (i, x) in [
            self.id,
            self.sequence,
            echo,
            sent as u64,
            received as u64,
            now as u64,
            applied,
        ]
        .iter()
        .enumerate()
        {
            b[8 + i * 8..16 + i * 8].copy_from_slice(&x.to_le_bytes());
        }
        let mut mac = self.mac.clone();
        mac.update(&b[..64]);
        b[64..].copy_from_slice(&mac.finalize().into_bytes()[..16]);
        Some(b)
    }
}
