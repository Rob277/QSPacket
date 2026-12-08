using Xunit;

// Avalonia's headless platform is global to the process: starting a session
// while another test class is running gives its windows to a dispatcher other
// tests are not on, which surfaces as a cross-thread ownership error in a full
// run and never when a test is run alone. The app tests are cheap, so they run
// one at a time rather than racing over that state.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
