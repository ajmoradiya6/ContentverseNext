using Contentverse.Capture.Agent;

try
{
    return await CaptureAgentApplication.RunAsync(args);
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Capture was cancelled.");
    return 10;
}
catch (Exception exception)
{
    AgentLog.Error(exception);
    Console.Error.WriteLine("Capture Agent could not complete the requested operation.");
    return 1;
}
