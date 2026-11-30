using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

public sealed class ViewerNativeRuntimeTests
{
    [Fact]
    public async Task WindowsX64Assimp_ImportsATriangleAndReleasesTheScene()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.NativeViewer.Tests.").FullName;
        try
        {
            string path = Path.Combine(root, "triangle.obj");
            await File.WriteAllTextAsync(path, "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
            string libraryPath = Path.Combine(AppContext.BaseDirectory, "BuiltInViewer", "QuickLook.Plugin",
                "QuickLook.Plugin.HelixViewer", "runtimes", "win-x64", "native", "assimp.dll");
            nint library = NativeLibrary.Load(libraryPath);
            try
            {
                var import = Marshal.GetDelegateForFunctionPointer<ImportFile>(NativeLibrary.GetExport(library, "aiImportFile"));
                var release = Marshal.GetDelegateForFunctionPointer<ReleaseImport>(NativeLibrary.GetExport(library, "aiReleaseImport"));
                var error = Marshal.GetDelegateForFunctionPointer<GetErrorString>(NativeLibrary.GetExport(library, "aiGetErrorString"));
                nint scene = import(path, 0);
                Assert.True(scene != 0, Marshal.PtrToStringUTF8(error()));
                release(scene);
            }
            finally { NativeLibrary.Free(library); }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint ImportFile([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint flags);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ReleaseImport(nint scene);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint GetErrorString();
}
