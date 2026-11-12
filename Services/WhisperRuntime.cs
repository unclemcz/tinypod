using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace tinypod.Services;

/// <summary>
/// The native runtime the transcription runs on.
///
/// Whisper.net picks the runtime itself, but it can only pick the CUDA one when
/// the CUDA *runtime* (cudart, cuBLAS) can be found by name. The NVIDIA driver
/// does not ship it — it is a separate download — so a machine with a perfectly
/// good GPU often ends up on the Vulkan build instead, which whisper.cpp drives
/// through the integrated graphics of the laptop and which is a good deal slower.
///
/// This class looks for the CUDA runtime where it usually is and loads it by its
/// full path. The loader of Whisper.net finds it afterwards by its name, checks
/// the driver with it and picks the CUDA build.
/// </summary>
public static class WhisperRuntime
{
    /// <summary>The CUDA runtime of the machine, when it was found.</summary>
    private const string Cudart = "libcudart.so.{0}";

    /// <summary>The matrix library of the CUDA runtime.</summary>
    private const string Cublas = "libcublas.so.{0}";

    /// <summary>The lightweight matrix library of the CUDA runtime.</summary>
    private const string CublasLt = "libcublasLt.so.{0}";

    private static bool _prepared;

    /// <summary>True when the CUDA runtime of the machine was found and loaded.</summary>
    public static bool CudaAvailable { get; private set; }

    /// <summary>
    /// True when the machine has the driver of NVIDIA. The driver is a part of
    /// the system and is installed even when the CUDA runtime is not — a machine
    /// with a driver but without the runtime ends up on a much slower path.
    /// </summary>
    public static bool HasDriver { get; private set; }

    /// <summary>Where the CUDA runtime was found; empty when it was not.</summary>
    public static string CudaDirectory { get; private set; } = string.Empty;

    /// <summary>
    /// The runtime the transcription runs on, as Whisper.net named it: "Cuda",
    /// "Cuda12", "Vulkan", "Cpu" and so on. It is only known after the first
    /// model has been loaded.
    /// </summary>
    public static string LoadedLibrary { get; private set; } = string.Empty;

    /// <summary>
    /// Raised when the runtime that is used has become known: the model has
    /// been loaded, and the loader of Whisper.net has picked the runtime for
    /// it. The name of the runtime is the one of the interface.
    ///
    /// It is raised on the thread that loaded the model — which is not the
    /// thread of the interface.
    /// </summary>
    public static event Action<string>? RuntimeLoaded;

    /// <summary>The version of the CUDA runtime that was loaded; zero when there is none.</summary>
    private static int _cudaMajor;

    /// <summary>
    /// The runtime the transcription runs on, for the interface: "CUDA",
    /// "Vulkan", "CPU" and so on. It is empty while it is not known.
    /// </summary>
    /// <remarks>
    /// The name Whisper.net picked is the truth, but it is only known after the
    /// first model has been loaded. Before that the CUDA runtime of the machine
    /// is what it will pick — it is first in the order of the loader.
    /// </remarks>
    public static string RuntimeName
    {
        get
        {
            if (!string.IsNullOrEmpty(LoadedLibrary))
            {
                return NameOf(LoadedLibrary);
            }

            if (_cudaMajor > 0)
            {
                return _cudaMajor >= 13 ? "CUDA" : $"CUDA {_cudaMajor}";
            }

            return string.Empty;
        }
    }

    /// <summary>The name of the runtime, as the interface writes it.</summary>
    private static string NameOf(string runtime) => runtime switch
    {
        "Cuda" => "CUDA",
        "Cuda12" => "CUDA 12",
        "Vulkan" => "Vulkan",
        "CoreML" => "CoreML",
        "OpenVino" => "OpenVINO",
        "Cpu" => "CPU",
        "CpuNoAvx" => "CPU (No AVX)",
        _ => runtime,
    };

    /// <summary>
    /// Makes the CUDA runtime of the machine findable. It runs before the first
    /// model is loaded, because the runtime is picked there and does not change
    /// afterwards.
    /// </summary>
    public static void Prepare()
    {
        if (_prepared)
        {
            return;
        }

        _prepared = true;

        // The runtime of the driver first: a driver of CUDA 12 cannot run the
        // runtime of CUDA 13, and the other way round it can.
        var driver = DriverCudaVersion();

        // The driver answers with the version of CUDA it supports as it is
        // written: 13020 is CUDA 13.2.
        var majors = driver > 0
            ? new[] { driver / 1000, 13, 12 }
            : new[] { 13, 12 };

        foreach (var major in majors.Distinct())
        {
            if (TryLoad(major))
            {
                return;
            }
        }
    }

    /// <summary>
    /// Remembers which runtime Whisper.net picked, so the page can show it.
    /// </summary>
    public static void NoteLoadedLibrary(string name)
    {
        LoadedLibrary = name;

        // The runtime is known now: the page shows it while the transcription runs.
        RuntimeLoaded?.Invoke(NameOf(name));
    }

    /// <summary>Loads the CUDA runtime of that version, when the machine has it.</summary>
    private static bool TryLoad(int major)
    {
        var cudart = Find(string.Format(Cudart, major));
        var cublas = Find(string.Format(Cublas, major));

        if (cudart is null || cublas is null)
        {
            // Without the matrix library the CUDA build of whisper.cpp cannot
            // work, so the runtime is not loaded at all.
            return false;
        }

        var cublasLt = Find(string.Format(CublasLt, major));

        try
        {
            // Loading by the full path puts the libraries into the process under
            // their own names, so the loader of Whisper.net — and the CUDA build
            // of whisper.cpp — find them by name afterwards.
            NativeLibrary.Load(cudart);
            NativeLibrary.Load(cublas);

            if (cublasLt is not null)
            {
                NativeLibrary.Load(cublasLt);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException)
        {
            return false;
        }

        CudaAvailable = true;
        CudaDirectory = Path.GetDirectoryName(cudart) ?? string.Empty;
        _cudaMajor = major;

        return true;
    }

    /// <summary>Looks for a library of the CUDA runtime; null when there is none.</summary>
    private static string? Find(string name)
    {
        foreach (var directory in CandidateDirectories())
        {
            var path = Path.Combine(directory, name);

            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    /// <summary>
    /// The directories the CUDA runtime is looked for in. The toolkit of CUDA
    /// comes first, then the copies that the local tools of the machine ship.
    /// </summary>
    private static IEnumerable<string> CandidateDirectories()
    {
        // The toolkit, when the machine has one.
        foreach (var variable in new[] { "CUDA_PATH", "CUDA_HOME" })
        {
            var path = Environment.GetEnvironmentVariable(variable);

            if (!string.IsNullOrEmpty(path))
            {
                yield return Path.Combine(path, "lib64");
                yield return Path.Combine(path, "lib");
            }
        }

        yield return "/usr/local/cuda/lib64";

        foreach (var directory in Directories("/usr/local", "cuda-*"))
        {
            yield return Path.Combine(directory, "lib64");
        }

        // The runtime that the local model runners ship with.
        foreach (var directory in Directories("/usr/local/lib/ollama", "cuda_v*"))
        {
            yield return directory;
        }

        // The NVIDIA packages of pip.
        foreach (var directory in PythonNvidiaDirectories())
        {
            yield return directory;
        }
    }

    /// <summary>The libraries of the NVIDIA packages of pip, under the home of the user.</summary>
    private static IEnumerable<string> PythonNvidiaDirectories()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (home.Length == 0)
        {
            yield break;
        }

        foreach (var python in Directories(Path.Combine(home, ".local", "lib"), "python3*"))
        {
            foreach (var packages in new[] { "site-packages", "dist-packages" })
            {
                var nvidia = Path.Combine(python, packages, "nvidia");

                if (!Directory.Exists(nvidia))
                {
                    continue;
                }

                foreach (var directory in Directories(nvidia, "*"))
                {
                    yield return Path.Combine(directory, "lib");
                }
            }
        }
    }

    /// <summary>The directories of a folder that match a pattern.</summary>
    private static IEnumerable<string> Directories(string root, string pattern)
    {
        try
        {
            if (!Directory.Exists(root))
            {
                return [];
            }

            return Directory.EnumerateDirectories(root, pattern);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// The version of CUDA the driver of the machine supports, or zero when there
    /// is no driver.
    /// </summary>
    private static int DriverCudaVersion()
    {
        try
        {
            if (!NativeLibrary.TryLoad("libcuda.so.1", out var handle) &&
                !NativeLibrary.TryLoad("libcuda.so", out handle))
            {
                return 0;
            }

            HasDriver = true;

            if (!NativeLibrary.TryGetExport(handle, "cuDriverGetVersion", out var export))
            {
                return 0;
            }

            var getVersion = Marshal.GetDelegateForFunctionPointer<GetDriverVersion>(export);

            // The driver writes the version into the pointer it is given, so the
            // signature has to carry it. A delegate without the parameter leaves
            // the driver writing to a random address.
            if (getVersion(out var version) != 0)
            {
                return 0;
            }

            return version;
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            return 0;
        }
    }

    /// <summary>The signature of `cuDriverGetVersion`: it writes the version out.</summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetDriverVersion(out int version);
}
