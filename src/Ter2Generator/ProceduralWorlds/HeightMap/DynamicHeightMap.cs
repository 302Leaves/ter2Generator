using System;
using System.Runtime.InteropServices;

namespace that
{
    public class DynamicHeightMap : HeightMap, IDisposable
    {

        [DllImport(ProcedularWorldsDll.DLL_NAME)]
        private static extern IntPtr HeightMap_Create();

        [DllImport(ProcedularWorldsDll.DLL_NAME)]
        private static extern void HeightMap_Destroy(IntPtr graph);

        public DynamicHeightMap() : base(HeightMap_Create())
        {
        }

        public void Dispose()
        {
            HeightMap_Destroy(Native);
            GC.SuppressFinalize(this);
        }

        ~DynamicHeightMap()
        {
            HeightMap_Destroy(Native);
        }
    }
}
