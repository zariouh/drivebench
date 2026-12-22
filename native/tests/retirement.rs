// Only a synthetic child, no external executable or real controller.
use std::{
    io::{BufRead, BufReader},
    process::{Command, Stdio},
    time::Duration,
};
#[test]
fn mock_writer() {
    match std::env::var("MOCK_WRITER").as_deref() {
        Ok("exit") => std::process::exit(9),
        Ok("stall") => {
            println!("ready");
            std::thread::sleep(Duration::from_secs(3));
        }
        _ => {}
    }
}
#[test]
fn confirm_exit_before_replacement() {
    for mode in ["stall", "exit"] {
        let mut child = Command::new(std::env::current_exe().unwrap())
            .args(["--exact", "mock_writer", "--nocapture"])
            .env("MOCK_WRITER", mode)
            .stdout(Stdio::piped())
            .spawn()
            .unwrap();
        if mode == "stall" {
            let mut lines = BufReader::new(child.stdout.take().unwrap()).lines();
            assert!(lines.any(|line| line.unwrap().trim() == "ready"));
            std::thread::sleep(Duration::from_millis(150));
            assert!(child.try_wait().unwrap().is_none());
            child.kill().unwrap();
        }
        let status = child.wait().unwrap();
        assert!(!status.success());
        if mode == "exit" {
            assert_eq!(status.code(), Some(9))
        }
    }
}
