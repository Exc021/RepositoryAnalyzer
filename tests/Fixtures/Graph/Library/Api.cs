#if NET10_0
using Result = System.Int64;
#else
using Result = System.Int32;
#endif
namespace GraphFixture;
public interface IWorker { Result Echo(Result value); }
public class Worker : IWorker
{
    public Worker() { }
    public virtual Result Echo(Result value) => value;
}
