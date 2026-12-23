#![forbid(unsafe_code)]
// Experimental listener and single-owner child. Only the supervised Windows
// child attaches a device. The compatibility probe is always dry.
use drivebench_engine::{
    bridge,
    control::{write, Tls},
    pipeline::Pipeline,
    transport::Binding,
};
use std::{
    io,
    process::Command,
    time::{Duration, Instant},
};
fn main() -> io::Result<()> {
    use drivebench_engine::controller;
    match std::env::args_os()
        .nth(1)
        .as_deref()
        .and_then(|a| a.to_str())
    {
        Some(mode @ ("--controller-dry" | "--controller")) => {
            // The supervisor sends this only after assigning the child Job.
            let mut header = [0; 4];
            std::io::Read::read_exact(&mut io::stdin(), &mut header)?;
            if &header != b"DBH1" {
                return Err(io::ErrorKind::InvalidData.into());
            }
            if mode == "--controller-dry" {
                // Keep the supervised dry fixture on the same startup framing.
                use std::io::Write;
                let mut out = io::stdout().lock();
                out.write_all(&[51, 52, 53, 54, 55, 56, 57])?;
                out.flush()?;
                drop(out);
                return controller::serve(controller::Dry);
            }
            #[cfg(windows)]
            if let Err(code) = drivebench_engine::windows::serve_target() {
                std::process::exit(code)
            }
            #[cfg(not(windows))]
            return Err(io::ErrorKind::Unsupported.into());
            #[cfg(windows)]
            return Ok(());
        }
        _ => (),
    }
    if std::env::args_os().nth(1).as_deref() == Some(std::ffi::OsStr::new("--listen")) {
        return listen();
    }
    let host = std::env::args_os()
        .nth(1)
        .ok_or(io::ErrorKind::InvalidInput)?;
    if !std::path::Path::new(&host).is_absolute() {
        return Err(io::ErrorKind::InvalidInput.into());
    }
    let (mut trust, config) = bridge::connect(io::stdin(), io::stdout())?;
    let binding = Binding {
        local: "127.0.0.1:0".parse().unwrap(),
        prefix: 24,
        usb_index: None,
    };
    let (listener, udp) = binding.bind(0)?;
    let invitation = trust.invite(Instant::now() + Duration::from_secs(10))?;
    write(
        &mut io::stdout(),
        &serde_json::json!({"op":"listening","port":listener.local_addr()?.port(),"token":invitation}),
    )?;
    let (tcp, peer) = listener.accept()?;
    if !binding.allows(peer) || !peer.ip().is_loopback() {
        return Err(io::ErrorKind::PermissionDenied.into());
    }
    tcp.set_read_timeout(Some(Duration::from_secs(3)))?;
    tcp.set_write_timeout(Some(Duration::from_secs(3)))?;
    tcp.set_nodelay(true)?;
    let mut tls = Tls::new(
        rustls::ServerConnection::new(config.into()).map_err(io::Error::other)?,
        tcp,
    );
    let session = trust.authenticate(&mut tls, false, udp.local_addr()?.port())?;
    let pipe = Pipeline::new(session)?;
    let mut command = Command::new(host);
    command
        .stdin(std::process::Stdio::null())
        .stdout(std::process::Stdio::null());
    let result =
        if std::env::args_os().nth(2).as_deref() == Some(std::ffi::OsStr::new("--rust-dry")) {
            pipe.run_native_dry(&mut tls, &udp, &mut command)
        } else {
            pipe.run_dry(&mut tls, &udp, &mut command)
        };
    if !pipe.confirmed() {
        return Err(io::ErrorKind::InvalidData.into());
    }
    match result {
        Err(e)
            if matches!(
                e.kind(),
                io::ErrorKind::UnexpectedEof
                    | io::ErrorKind::BrokenPipe
                    | io::ErrorKind::ConnectionReset
                    | io::ErrorKind::ConnectionAborted
            ) =>
        {
            Ok(())
        }
        other => other,
    }
}

fn listen() -> io::Result<()> {
    use std::sync::Arc;
    let mut args = std::env::args().skip(2);
    let invalid = || io::Error::from(io::ErrorKind::InvalidInput);
    let local = args
        .next()
        .ok_or_else(invalid)?
        .parse()
        .map_err(|_| invalid())?;
    let prefix = args
        .next()
        .ok_or_else(invalid)?
        .parse()
        .map_err(|_| invalid())?;
    let index: u32 = args
        .next()
        .ok_or_else(invalid)?
        .parse()
        .map_err(|_| invalid())?;
    let port = args
        .next()
        .ok_or_else(invalid)?
        .parse()
        .map_err(|_| invalid())?;
    #[cfg(windows)]
    drivebench_engine::windows::watch_supervisor(
        args.next()
            .ok_or_else(invalid)?
            .parse()
            .map_err(|_| invalid())?,
    )?;
    #[cfg(not(windows))]
    let _pid = args.next();
    let direct = match args.next().as_deref() {
        Some("native-dry") => Some(false),
        #[cfg(windows)]
        Some("native") => Some(true),
        None => None,
        _ => return Err(invalid()),
    };
    let binding = Binding {
        local,
        prefix,
        usb_index: (index != 0).then_some(index),
    };
    let (listener, udp) = binding.bind(port)?;
    let (mut trust, config) = bridge::connect(io::stdin(), io::stdout())?;
    trust.delegate_invitations()?;
    let config = Arc::new(config);
    let input = udp.local_addr()?.port();
    write(
        &mut io::stdout(),
        &serde_json::json!({"op":"bound","port":listener.local_addr()?.port(),"input":input}),
    )?;
    loop {
        let (tcp, peer) = listener.accept()?;
        let accepted = drivebench_engine::host::clock().0;
        let started = Instant::now();
        if !binding.allows(peer) {
            continue;
        }
        #[cfg(windows)]
        if local.is_ipv4() && index != 0 {
            drivebench_engine::windows::pin_stream(&tcp, index)?;
        }
        tcp.set_read_timeout(Some(Duration::from_secs(3)))?;
        tcp.set_write_timeout(Some(Duration::from_secs(3)))?;
        tcp.set_nodelay(true)?;
        let mut tls = Tls::new(
            rustls::ServerConnection::new(config.clone()).map_err(io::Error::other)?,
            tcp,
        );
        let mut saved = false;
        if let Ok(mut session) = trust.authenticate(&mut tls, index != 0, input) {
            let authenticated = drivebench_engine::host::clock().0;
            let destination = session.take_capture().filter(|_| direct.is_some());
            let id = session.id;
            let mut pipeline = Pipeline::new(session)?;
            if destination.is_some() {
                let mut capture = drivebench_engine::capture::Capture::new(id);
                capture.connection(accepted, authenticated);
                pipeline.capture = Some(capture);
            }
            let _ = pipeline.supervised(&mut tls, &udp, direct);
            if let (Some(trace), Some(path)) = (pipeline.capture.take(), destination) {
                saved = trace.save(&path).is_ok();
            }
        }
        write(
            &mut io::stdout(),
            &serde_json::json!({"op":"ended","recorded":saved}),
        )?;
        std::thread::sleep(Duration::from_millis(100).saturating_sub(started.elapsed()));
    }
}
