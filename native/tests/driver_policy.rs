// Compile the same policy on non-Windows runners without loading a driver.
#[path = "../vendor/vigem-client/src/policy.rs"]
mod policy;

#[test]
fn wait_only_for_pending_io_and_preserve_completion_errors() {
    assert_eq!(policy::complete(Ok(()), || panic!()), Ok(()));
    assert_eq!(policy::complete(Err(5), || panic!()), Err(5));
    assert_eq!(policy::complete(Err(997), || Ok(())), Ok(()));
    assert_eq!(policy::complete(Err(997), || Err(995)), Err(995));
}

#[test]
fn attachment_stops_on_success_permanent_failure_or_exhaustion() {
    for code in [5, 6, 995, 1167] {
        assert_eq!(policy::attach(|serial| {
            assert_eq!(serial, 1);
            Err(code)
        }), Err(code));
    }
    assert_eq!(policy::attach(|serial| if serial < 3 { Err(183) } else { Ok(()) }), Ok(3));
    let mut attempts = 0;
    assert_eq!(policy::attach(|_| {
        attempts += 1;
        Err(183)
    }), Err(183));
    assert_eq!(attempts, 32);
}
