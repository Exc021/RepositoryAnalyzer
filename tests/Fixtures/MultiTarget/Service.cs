#if NET10_0
using Result = System.Int64;
#else
using Result = System.Int32;
#endif

namespace Demo.Core;

public interface IContract
{
    int Run(int value);
}

public partial class Service<T> : IContract
{
    public int Run(int value) => value;
    public string Run(string value) => value;
    public Result TargetValue() => default;
    public partial void Hook();
    public int Value { get; set; }
    public class Nested
    {
        public void Act() { }
    }
}
