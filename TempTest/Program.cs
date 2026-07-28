using System;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using System.IO;
using System.Threading.Tasks;

class Program
{
    static async Task Main()
    {
        try 
        {
            using var http = new HttpClient();
            var json = await http.GetStringAsync("https://raw.githubusercontent.com/thiagobodruk/bible/master/json/en_kjv.json");
            using var doc = JsonDocument.Parse(json);
            Console.WriteLine("Parsed KJV json successfully. First book name: " + doc.RootElement[0].GetProperty("name").GetString());
        }
        catch(Exception ex)
        {
            Console.WriteLine("KJV exception: " + ex.ToString());
        }
    }
}
