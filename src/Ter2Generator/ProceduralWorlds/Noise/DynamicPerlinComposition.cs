using System.Runtime.InteropServices;
using System;

namespace that
{
    public class DynamicPerlinComposition : PerlinComposition, IDisposable
    {
        [DllImport(ProcedularWorldsDll.DLL_NAME)]
        private static extern IntPtr PerlinComposition_Create();

        [DllImport(ProcedularWorldsDll.DLL_NAME)]
        private static extern void PerlinComposition_Destroy(IntPtr generator);

        DynamicPerlinComposition() : base(PerlinComposition_Create())
        {
        }

        public void Dispose()
        {
            PerlinComposition_Destroy(_native);
            GC.SuppressFinalize(this);
        }

        ~DynamicPerlinComposition()
        {
            PerlinComposition_Destroy(_native);
        }
    }
}
