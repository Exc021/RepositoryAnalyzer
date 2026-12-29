using GraphFixture;
public class Consumer
{
    public void Run()
    {
        var worker = new Worker();
        worker.Echo(1);
    }
}
