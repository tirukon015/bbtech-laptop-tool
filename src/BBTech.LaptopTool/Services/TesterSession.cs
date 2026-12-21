using System;
using BBTech.Core.Records;

namespace BBTech.LaptopTool.Services
{
    /// <summary>
    /// 2.14: the employee who is testing now ("Add Tester"). While one is set, every result recorded is marked with that
    /// name, so several employees can work on the same inspection one after another without saving in between. It lasts
    /// while the session lasts (it is kept when the work moves to another department's screen) and ends at Home. It is
    /// never stored: what is kept is the name on each result.
    /// </summary>
    public static class TesterSession
    {
        public static DirectoryEmployee Current { get; private set; }

        /// <summary>Raised when the tester changes (on the thread that changed it).</summary>
        public static event Action Changed;

        public static void Set(DirectoryEmployee employee)
        {
            Current = employee == null || string.IsNullOrWhiteSpace(employee.Name) ? null : employee;
            Changed?.Invoke();
        }

        public static void Clear() { if (Current != null) Set(null); }
    }
}
