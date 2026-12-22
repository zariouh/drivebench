use base64::{engine::general_purpose::URL_SAFE_NO_PAD as URL, Engine};
use drivebench_engine::control::{read, write, Trust};
use hmac::{Hmac, Mac};
use rustls::{
    ClientConfig, ClientConnection, RootCertStore, ServerConfig, ServerConnection, StreamOwned,
};
use serde_json::json;
use sha2::Sha256;
use std::{
    net::{TcpListener, TcpStream},
    sync::Arc,
    thread,
    time::{Duration, Instant},
};
fn setup(s: TcpStream) -> TcpStream {
    let bound = Some(Duration::from_secs(2));
    s.set_read_timeout(bound).unwrap();
    s.set_write_timeout(bound).unwrap();
    s.set_nodelay(true).unwrap();
    s
}
#[test]
fn authentication() {
    exercise(false, false)
}
#[test]
fn broker_authentication() {
    exercise(true, false)
}
#[test]
fn native_host_authentication() {
    exercise(true, true)
}
fn exercise(broker: bool, native: bool) {
    let identity = rcgen::generate_simple_self_signed(vec!["localhost".into()]).unwrap();
    let cert = identity.cert.der().clone();
    let mut child = None;
    let mut trust = if broker {
        use std::process::{Command, Stdio};
        let mut c = drivebench_engine::host::Process(
            Command::new("dotnet")
                .args(["oracle/bin/Release/net10.0/Oracle.dll", "--broker"])
                .stdin(Stdio::piped())
                .stdout(Stdio::piped())
                .spawn()
                .unwrap(),
        );
        let (trust, _identity) = drivebench_engine::bridge::connect(
            c.0.stdout.take().unwrap(),
            c.0.stdin.take().unwrap(),
        )
        .unwrap();
        child = Some(c);
        trust
    } else {
        Trust::new(cert.as_ref())
    };
    let pin = trust.fingerprint().to_owned();
    let invite = trust
        .invite(Instant::now() + Duration::from_secs(10))
        .unwrap();
    let mut roots = RootCertStore::empty();
    roots.add(cert.clone()).unwrap();
    let client = Arc::new(
        ClientConfig::builder_with_provider(rustls::crypto::ring::default_provider().into())
            .with_safe_default_protocol_versions()
            .unwrap()
            .with_root_certificates(roots)
            .with_no_client_auth(),
    );
    let server = Arc::new(
        ServerConfig::builder_with_provider(rustls::crypto::ring::default_provider().into())
            .with_safe_default_protocol_versions()
            .unwrap()
            .with_no_client_auth()
            .with_single_cert(
                vec![cert],
                rustls::pki_types::PrivatePkcs8KeyDer::from(identity.key_pair.serialize_der())
                    .into(),
            )
            .unwrap(),
    );
    let listen = TcpListener::bind("127.0.0.1:0").unwrap();
    let addr = listen.local_addr().unwrap();
    let phone = std::net::UdpSocket::bind("127.0.0.1:0").unwrap();
    let server_udp = std::net::UdpSocket::bind("127.0.0.1:0").unwrap();
    phone.connect(server_udp.local_addr().unwrap()).unwrap();
    if !broker {
        server_udp.connect(phone.local_addr().unwrap()).unwrap();
    }
    phone
        .set_read_timeout(Some(Duration::from_secs(2)))
        .unwrap();
    let owner = thread::spawn(move || {
        for (i, outcome) in [false, true, false, true, false].into_iter().enumerate() {
            if !broker && i == 3 {
                trust = Trust::new(identity.cert.der().as_ref());
                trust.restore(&json!({"Version":2,"Devices":[{"Id":URL.encode([5;32]),"Secret":URL.encode([6;32])}]})).unwrap();
            }
            let mut tls = StreamOwned::new(
                ServerConnection::new(server.clone()).unwrap(),
                setup(listen.accept().unwrap().0),
            );
            let result =
                trust.authenticate(&mut tls, true, server_udp.local_addr().unwrap().port());
            assert_eq!(result.is_ok(), outcome);
            if let Ok(mut session) = result {
                if i == 1 && !broker {
                    use drivebench_engine::{
                        control::Backend, pipeline::Pipeline, receiver::Event,
                    };
                    let pipe = Pipeline::new(session).unwrap();
                    pipe.status(
                        Backend {
                            ready: true,
                            verified_neutral: true,
                            real: false,
                        },
                        1000000,
                        1000000,
                    )
                    .unwrap();
                    thread::scope(|scope| {
                        let writer = scope.spawn(|| {
                            let mut seen = Vec::new();
                            pipe.mailbox
                                .writer(|e| {
                                    seen.push(e);
                                    Ok(())
                                })
                                .unwrap();
                            assert_eq!(seen.first(), Some(&Event::Neutral));
                            assert!(seen.iter().any(|e| matches!(e, Event::Move { .. })));
                            assert_eq!(seen.last(), Some(&Event::Neutral));
                        });
                        let worker =
                            scope.spawn(|| pipe.udp_worker(&server_udp, || 1001000).unwrap());
                        assert!(pipe.control_worker(&mut tls, || 1001000).is_err());
                        worker.join().unwrap();
                        writer.join().unwrap();
                    });
                    continue;
                }
                if broker {
                    let pipe = drivebench_engine::pipeline::Pipeline::new(session).unwrap();
                    let result = if native {
                        pipe.run_native_dry(
                            &mut tls,
                            &server_udp,
                            &mut std::process::Command::new(env!("CARGO_BIN_EXE_native-host")),
                        )
                    } else {
                        pipe.run_dry(&mut tls,&server_udp,std::process::Command::new("dotnet").arg("../src/DriveBench.Host/bin/Release/net10.0-windows/DriveBench.Host.dll"))
                    };
                    assert!(pipe.confirmed(), "{result:?}");
                    assert!(matches!(
                        result.unwrap_err().kind(),
                        std::io::ErrorKind::UnexpectedEof
                            | std::io::ErrorKind::BrokenPipe
                            | std::io::ErrorKind::ConnectionReset
                            | std::io::ErrorKind::ConnectionAborted
                    ));
                    continue;
                }
                let mut commands = drivebench_engine::control::Commands::default();
                let backend = drivebench_engine::control::Backend {
                    ready: true,
                    verified_neutral: true,
                    real: false,
                };
                for round in 0..8 {
                    let time = 1000000 + round * 5000;
                    write(&mut tls, &json!({"type":"tick","pc1":time})).unwrap();
                    let reply = read(&mut tls).unwrap();
                    commands
                        .reply(&mut session.input, time, time + 400, &reply, backend)
                        .unwrap();
                    write(&mut tls, &commands.ack(&session.input, time + 400, backend)).unwrap();
                }
                assert!(read(&mut tls).is_err());
                assert_eq!(
                    session.input.close(),
                    drivebench_engine::receiver::Event::Neutral
                );
                tls.conn.send_close_notify();
                let _ = std::io::Write::flush(&mut tls);
            }
        }
    });
    let device = URL.encode([5; 32]);
    let mut saved = None;
    for i in 0..5 {
        let mut tls = StreamOwned::new(
            ClientConnection::new(client.clone(), "localhost".try_into().unwrap()).unwrap(),
            setup(TcpStream::connect(addr).unwrap()),
        );
        let mut h = json!({"v":1,"auth":2,"automaticControls":1,"gameButton":2,"digitalButtons":1,"recovery":4,"link":"usb","resume":i>=3,"device":device,"token":invite,"enrollDevice":device,"enrollCredential":URL.encode([6;32])});
        if i == 0 {
            h["token"] = URL.encode([0; 32]).into()
        }
        write(&mut tls, &h).unwrap();
        if i >= 3 {
            let challenge = read(&mut tls).unwrap();
            let mut mac = Hmac::<Sha256>::new_from_slice(&[6; 32]).unwrap();
            mac.update(
                format!(
                    "DriveBench reconnect v2\n{pin}\n{device}\n{}",
                    challenge["nonce"].as_str().unwrap()
                )
                .as_bytes(),
            );
            let proof = saved.get_or_insert_with(|| URL.encode(mac.finalize().into_bytes()));
            write(&mut tls, &json!({"type":"proof","proof":proof})).unwrap();
        }
        if i == 1 || i == 3 {
            let v = read(&mut tls).unwrap();
            assert_eq!(v["type"], "welcome");
            assert_eq!(v["digitalInputBytes"], 180);
            assert_eq!(v["movementRateMax"], 500);
            for i in 0..8 {
                let tick = read(&mut tls).unwrap();
                let now = if broker {
                    drivebench_engine::host::clock().0
                } else {
                    tick["pc1"].as_i64().unwrap() + 100
                };
                write(
                    &mut tls,
                    &json!({"phone2":now,"phone3":now,"request":0,"command":"none"}),
                )
                .unwrap();
                let ack = read(&mut tls).unwrap();
                assert_eq!(ack["sync"], i == 7);
                assert_eq!(ack["armed"], false);
            }
            if i == 1 {
                use base64::engine::general_purpose::STANDARD;
                let key = STANDARD.decode(v["inputKey"].as_str().unwrap()).unwrap();
                let status = STANDARD.decode(v["statusKey"].as_str().unwrap()).unwrap();
                if broker {
                    use drivebench_engine::host::clock;
                    let send = |seq: u64, epoch: u8| {
                        let mut data = [0; 96];
                        data[..6].copy_from_slice(b"DRC1\x04\x01");
                        data[6] = if epoch == 1 { 66 } else { 67 };
                        data[8..16].copy_from_slice(&v["session"].as_u64().unwrap().to_le_bytes());
                        data[16..24].copy_from_slice(&seq.to_le_bytes());
                        let now = clock().0;
                        for offset in [24, 32] {
                            data[offset..offset + 8].copy_from_slice(&now.to_le_bytes())
                        }
                        data[40] = epoch;
                        if epoch == 2 {
                            data[48] = seq as u8
                        }
                        let mut mac = Hmac::<Sha256>::new_from_slice(&key).unwrap();
                        mac.update(&data[..80]);
                        data[80..].copy_from_slice(&mac.finalize().into_bytes()[..16]);
                        phone.send(&data).unwrap();
                        let mut response = [0; 80];
                        assert_eq!(phone.recv(&mut response).unwrap(), 80);
                        let mut check = Hmac::<Sha256>::new_from_slice(&status).unwrap();
                        check.update(&response[..64]);
                        check.verify_truncated_left(&response[64..]).unwrap();
                        assert_eq!(response[24], seq as u8);
                        u64::from_le_bytes(response[56..64].try_into().unwrap())
                    };
                    read(&mut tls).unwrap();
                    let phone2 = clock().0;
                    assert_eq!(send(1, 1), 0);
                    write(&mut tls,&json!({"phone2":phone2,"phone3":clock().0,"command":"arm","request":1,"gyro":false,"epoch":1})).unwrap();
                    assert_eq!(read(&mut tls).unwrap()["armed"], true);
                    send(2, 2);
                    thread::sleep(Duration::from_millis(50));
                    assert!(send(3, 2) >= 2);
                } else {
                    for seq in 1..=2u64 {
                        let mut bytes = [0; 96];
                        bytes[..6].copy_from_slice(b"DRC1\x04\x01");
                        bytes[6] = if seq == 1 { 66 } else { 67 };
                        bytes[8..16].copy_from_slice(&v["session"].as_u64().unwrap().to_le_bytes());
                        bytes[16..24].copy_from_slice(&seq.to_le_bytes());
                        for offset in [24, 32] {
                            bytes[offset..offset + 8].copy_from_slice(&1001100i64.to_le_bytes())
                        }
                        bytes[40] = seq as u8;
                        if seq == 2 {
                            bytes[48] = 10;
                        }
                        let mut mac = Hmac::<Sha256>::new_from_slice(&key).unwrap();
                        mac.update(&bytes[..80]);
                        bytes[80..].copy_from_slice(&mac.finalize().into_bytes()[..16]);
                        phone.send(&bytes).unwrap();
                        if seq == 1 {
                            let mut response = [0; 80];
                            assert_eq!(phone.recv(&mut response).unwrap(), 80);
                            let mut check = Hmac::<Sha256>::new_from_slice(&status).unwrap();
                            check.update(&response[..64]);
                            check.verify_truncated_left(&response[64..]).unwrap();
                            assert_eq!(response[24], 1);
                        }
                        read(&mut tls).unwrap();
                        write(&mut tls,&json!({"phone2":1001100,"phone3":1001100,"command":"arm","request":1,"gyro":false,"epoch":1})).unwrap();
                        assert_eq!(read(&mut tls).unwrap()["armed"], true);
                    }
                }
            }
            tls.conn.send_close_notify();
            std::io::Write::flush(&mut tls).unwrap();
        } else {
            assert!(read(&mut tls).is_err())
        }
    }
    owner.join().unwrap();
    if let Some(mut c) = child {
        assert!(c.0.wait().unwrap().success());
    }
}

#[test]
fn control_frame_limit_is_atomic() {
    let mut bytes = Vec::new();
    let boundary = serde_json::Value::String("x".repeat(4094));
    drivebench_engine::control::write(&mut bytes, &boundary).unwrap();
    assert_eq!(bytes.len(), 4098);
    assert_eq!(
        drivebench_engine::control::read(&mut &bytes[..]).unwrap(),
        boundary
    );
    bytes.clear();
    let oversized = serde_json::Value::String("x".repeat(4095));
    assert!(drivebench_engine::control::write(&mut bytes, &oversized).is_err());
    assert!(bytes.is_empty());
}
