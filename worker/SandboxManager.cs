using Docker.DotNet;
using Docker.DotNet.Models;
using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives.Tar;
using SharpCompress.Common;
using SharpCompress.Writers;

using System.Threading.Tasks;
using SharpCompress.Writers.Tar;

namespace worker
{
    public class SandboxManager
    {
        private readonly DockerClient _dockerClient = new DockerClientConfiguration(new Uri("npipe://./pipe/docker_engine")).CreateClient();

        public async Task<string> ExecuteCodeAsync(string code, string language, string taskId)
        {
            string ext = GetExtension(language);
            string fileName = $"code.{ext}";
            string outputPath = "/tmp/output.txt";

            CreateContainerResponse? container = null;
            try
            {
                container = await _dockerClient.Containers.CreateContainerAsync(new CreateContainerParameters
                {
                    Image = GetDockerImage(language),
                    User = "nobody",
                    WorkingDir = "/tmp",
                    HostConfig = new HostConfig
                    {
                        NetworkMode = "none",
                        Memory = 512 * 1024 * 1024,
                        NanoCPUs = 500_000_000,
                        CapDrop = new List<string> { "ALL" },
                        SecurityOpt = new List<string> { "no-new-privileges:true" },
                    },
                    Cmd = new List<string> { "sleep", "300" }
                });

                await _dockerClient.Containers.StartContainerAsync(container.ID, null);
                
                // Небольшая задержка для гарантии готовности контейнера
                await Task.Delay(100);
                
                await CopyFileToContainerAsync(container.ID, fileName, code);

                // ✅ Создаем exec команду
                var execConfig = new ContainerExecCreateParameters
                {
                    Cmd = GetExecuteCommand(language, fileName),
                    AttachStderr = true,
                    AttachStdout = true,
                };

                var execResponse = await _dockerClient.Exec.ExecCreateContainerAsync(
                    container.ID,
                    execConfig
                );

                // ✅ Запускаем exec (detached mode)
                await _dockerClient.Exec.StartContainerExecAsync(execResponse.ID);

                // Ждем завершения
                ContainerExecInspectResponse inspect;
                var timeout = TimeSpan.FromSeconds(35);
                var start = DateTime.UtcNow;

                do
                {
                    if (DateTime.UtcNow - start > timeout)
                    {
                        await _dockerClient.Containers.RemoveContainerAsync(
                            container.ID,
                            new ContainerRemoveParameters { Force = true }
                        );
                        return "ExitCode=-1\n[Timeout: execution exceeded 35 seconds]";
                    }

                    await Task.Delay(500);
                    inspect = await _dockerClient.Exec.InspectContainerExecAsync(execResponse.ID);
                }
                while (inspect.Running);

                // Читаем результат
                string output = await ReadFileFromContainerAsync(container.ID, outputPath);

                await _dockerClient.Containers.RemoveContainerAsync(
                    container.ID,
                    new ContainerRemoveParameters { Force = true }
                );

                long exitCode = inspect.ExitCode;
                return $"ExitCode={exitCode}\n{output}";
            }
            catch (Exception ex)
            {
                if (container != null)
                {
                    try
                    {
                        await _dockerClient.Containers.RemoveContainerAsync(
                            container.ID,
                            new ContainerRemoveParameters { Force = true }
                        );
                    }
                    catch { }
                }
                return $"ExitCode=-1\n[Error: {ex.Message}]";
            }
        }
        private async Task<string?> CopyFileFromContainerAsync(string containerId, string filePath)
        {
            try
            {
                var stream = await _dockerClient.Containers.GetArchiveFromContainerAsync(
                    containerId,
                    new GetArchiveFromContainerParameters { Path = filePath },
                    false
                );
                using var tarStream = new System.IO.Compression.GZipStream(stream.Stream, System.IO.Compression.CompressionMode.Decompress);
                using var reader = new StreamReader(tarStream);
                return reader.ReadToEnd();
            }
            catch
            {
                return null;
            }
        }

        // для логов пока не используется
        // private async Task<string> ReadOutputAsync(string taskId,string containerId)
        // {
        //     string outputPath = Path.Combine("/shared", $"task_{taskId}", "output.txt");
        //     var stream = await _dockerClient.Containers.GetContainerLogsAsync(id: containerId, new ContainerLogsParameters
        //     {
        //         Follow = false,
        //         ShowStdout = true,
        //         ShowStderr = true,
        //         Tail = "all"
        //     }, CancellationToken.None);

        //     using var reader = new StreamReader(stream);
        //     string output = await reader.ReadToEndAsync();
        //     return output;
        // }
        private async Task CopyFileToContainerAsync(string containerId, string fileName, string content)
        {
            byte[] tarData;
            
            using (var memStream = new MemoryStream())
            {
                var writerOptions = new TarWriterOptions(CompressionType.None, false)
                {
                    LeaveStreamOpen = true,
                };

                using (var tarWriter = new TarWriter(memStream, writerOptions))
                {
                    using var fileData = new MemoryStream(Encoding.UTF8.GetBytes(content));
                    tarWriter.Write(fileName, fileData, DateTime.UtcNow);
                }

                tarData = memStream.ToArray();
            }

            using var tarStream = new MemoryStream(tarData);

            await _dockerClient.Containers.ExtractArchiveToContainerAsync(
                containerId,
                new ContainerPathStatParameters { Path = "/tmp" },
                tarStream
            );
        }

        // 📤 Чтение файла из контейнера
        private async Task<string> ReadFileFromContainerAsync(string containerId, string filePath)
        {
            try
            {
                var response = await _dockerClient.Containers.GetArchiveFromContainerAsync(containerId, new GetArchiveFromContainerParameters { Path = filePath }, false);
                using var tarStream = response.Stream;
                using var memStream = new MemoryStream();
                await tarStream.CopyToAsync(memStream);
                memStream.Seek(0, SeekOrigin.Begin);

                using var tar = TarArchive.Open(memStream);
                foreach (var entry in tar.Entries)
                {
                    if (!entry.IsDirectory)
                    {
                        using var reader = new StreamReader(entry.OpenEntryStream());
                        return await reader.ReadToEndAsync();
                    }
                }
            }
            catch(Exception ex)
            {
                return $"[Ошибка: файл вывода не создан]{ex}";
            }

            return "";
        }
        private static string GetExtension(string language) => language switch
        {
            "python" => "py",
            "cpp" => "cpp",
            "csharp" => "cs",
            "java" => "java",
            _ => "txt"
        };

        private static string GetDockerImage(string language) => language switch
        {
            "cpp" => "vpt_learndocker-c-sandbox",
            "csharp" => "vpt_learndocker-csharp-sandbox",
            "python" => "vpt_learndocker-python-sandbox:latest",
            "java" => "vpt_learndocker-java-sandbox:latest",
            _ => throw new ArgumentException("Unsupported language")
        };
        private static List<string> GetExecuteCommand(string language, string fileName) => language switch
        {
            "cpp" => new List<string> 
            {
                "sh", "-c", 
                $"g++ /tmp/{fileName} -o /tmp/a.out && timeout 30 /tmp/a.out > /tmp/output.txt 2>&1 || echo 'Execution failed' > /tmp/output.txt"
            },
            "csharp" => new List<string> { "sh", "-c", 
                $"export HOME=/tmp && export DOTNET_CLI_HOME=/tmp && timeout 30 dotnet-script '/tmp/{fileName}' > '/tmp/output.txt' 2>&1 || echo 'Execution failed' > '/tmp/output.txt'" },

            "python" => new List<string> 
            {
                "sh", "-c",
                $"timeout 30 python3 /tmp/{fileName} > /tmp/output.txt 2>&1 || echo 'Execution failed' > /tmp/output.txt"
            },
            
            "java" => new List<string>
            {
                "sh", "-c",
                $"javac /tmp/{fileName} -d /tmp && timeout 30 java -cp /tmp Main > /tmp/output.txt 2>&1 || echo 'Execution failed' > /tmp/output.txt"
            },
            
            _ => throw new ArgumentException("Unsupported language")
        };
    }
}