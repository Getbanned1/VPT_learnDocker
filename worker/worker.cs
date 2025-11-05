using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System.Text;
using Docker.DotNet;
using Docker.DotNet.Models;
using System.IO;
using System.Threading.Tasks;
using System.Text.Json;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Serialization;

namespace worker
{
    public class CodeExecutionTask
    {
        [JsonPropertyName("code")]
        public string Code { get; set; } = "";
        
        [JsonPropertyName("language")]
        public string Language { get; set; } = "";
        
        [JsonPropertyName("task_id")]
        public string TaskId { get; set; } = "";
    }
    public class Worker
    {
        private static readonly DockerClient _dockerClient = new DockerClientConfiguration(new Uri("npipe://./pipe/docker_engine")).CreateClient(); // Для Windows
            // _dockerClient = new DockerClientConfiguration(new Uri("unix:///var/run/docker.sock")).CreateClient(); // Для Linux
        private static readonly string _supabaseUrl = Environment.GetEnvironmentVariable("SUPABASE_URL");
        private static readonly string _supabaseKey = Environment.GetEnvironmentVariable("SUPABASE_KEY");
        public static async Task Main()
        {
            var factory = new ConnectionFactory { HostName = "localhost" };//{ //Uri = new Uri("amqp://guest:guest@localhost:15672/") };
            var connection = factory.CreateConnection();
            var channel = connection.CreateModel();

            //channel.QueueDeclare("task_queue", true, false, false);

            var consumer = new EventingBasicConsumer(channel);
            // consumer.Received += async (model, ea) =>
            // {
            //     try
            //     {
            //         var body = ea.Body.ToArray();
            //         var message = Encoding.UTF8.GetString(body);
            //         var task = JsonSerializer.Deserialize<Dictionary<string, object>>(message);

            //         if (task == null) return;

            //         string code = task.TryGetValue("code", out var codeObj) ? codeObj?.ToString() ?? "" : "";
            //         string language = task.TryGetValue("language", out var langObj) ? langObj?.ToString() ?? "" : "";
            //         string taskId = task.TryGetValue("task_id", out var idObj) ? idObj?.ToString() ?? Guid.NewGuid().ToString() : "";
            //         string result = ProcessTaskAsync(code, language, taskId).GetAwaiter().GetResult();
            
            //         Console.WriteLine("=== Task Result ===");
            //         Console.WriteLine($"Task ID: {taskId}");
            //         Console.WriteLine($"Language: {language}");
            //         Console.WriteLine($"Output:\n{result}");
            //         Console.WriteLine("==================\n");
            //     }
            //     catch (Exception ex)
            //     {
            //         Console.WriteLine($"Error: {ex.Message}");
            //         channel.BasicNack(ea.DeliveryTag, false, true);
            //         channel.BasicConsume("task_queue", false, consumer);
            //     }

            // };
            
            consumer.Received += async (model, ea) =>
            {
                try
                {
                    var body = ea.Body.ToArray();
                    var message = Encoding.UTF8.GetString(body);
                    
                    // Правильная десериализация с обработкой null
                    var task = JsonSerializer.Deserialize<CodeExecutionTask>(message);
                    
                    if (task == null) 
                    {
                        Console.WriteLine("Failed to deserialize task");
                        channel.BasicNack(ea.DeliveryTag, false, false);
                        return;
                    }

                    // Генерируем TaskId если не указан
                    string taskId = string.IsNullOrWhiteSpace(task.TaskId) 
                        ? Guid.NewGuid().ToString() 
                        : task.TaskId;

                    Console.WriteLine($"[Task {taskId}] Received: {task.Language}");
                    Console.WriteLine($"[Task {taskId}] Code length: {task.Code.Length} chars");

                    // ВАЖНО: используйте await вместо GetAwaiter().GetResult()
                    string result = ProcessTaskAsync(task.Code, task.Language, taskId).GetAwaiter().GetResult();;
                    
                    Console.WriteLine("=== Task Result ===");
                    Console.WriteLine($"Task ID: {taskId}");
                    Console.WriteLine($"Language: {task.Language}");
                    Console.WriteLine($"Output:\n{result}");
                    Console.WriteLine("==================\n");

                    // Подтверждаем обработку сообщения
                    channel.BasicAck(ea.DeliveryTag, false);
                }
                catch (JsonException jsonEx)
                {
                    Console.WriteLine($"JSON Parse Error: {jsonEx.Message}");
                    Console.WriteLine($"Raw message: {Encoding.UTF8.GetString(ea.Body.ToArray())}");
                    channel.BasicNack(ea.DeliveryTag, false, false); // не возвращаем в очередь
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error: {ex.Message}");
                    Console.WriteLine($"Stack: {ex.StackTrace}");
                    channel.BasicNack(ea.DeliveryTag, false, true); // возвращаем в очередь
                }
            };


            channel.BasicConsume("task_queue", false, consumer);
            Console.WriteLine("Worker started. Press [enter] to exit.");
            
            Console.ReadLine();
        }

        private static SandboxManager _sandboxManager = new SandboxManager();
        public static async Task<string> ProcessTaskAsync(string code, string language, string taskId)
        {

            string output = await _sandboxManager.ExecuteCodeAsync(code, language, taskId);

            return output;
            // Обработка вывода
        }

        private static async Task UpdateTaskStatus(string taskId, string status, string output)
        {
            using var httpClient = new HttpClient();
            var request = new HttpRequestMessage(HttpMethod.Patch, $"{_supabaseUrl}/rest/v1/compilation_tasks?id=eq.{taskId}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _supabaseKey);
            request.Content = new StringContent(JsonSerializer.Serialize(new {
                status,
                output,
                exec_time = DateTime.UtcNow - DateTime.UtcNow
            }), Encoding.UTF8, "application/json");
            
            await httpClient.SendAsync(request);
        }
    }
}
