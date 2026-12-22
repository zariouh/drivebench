#![forbid(unsafe_code)]
use drivebench_engine::controller;
fn main() -> std::io::Result<()> {
    // No live-target activation until device ownership and retirement are proven.
    if std::env::args_os().skip(1).ne(["--dry-run"]) {
        return Err(std::io::ErrorKind::PermissionDenied.into());
    }
    controller::serve(controller::Dry)
}
