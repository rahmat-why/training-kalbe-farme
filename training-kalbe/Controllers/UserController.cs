using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using System.Text.Json;

namespace training_kalbe.Controllers
{
    [Authorize]
    public class UserController : Controller
    {
        private readonly IConfiguration _configuration;

        public UserController(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        public IActionResult Index()
        {
            return View();
        }

        [HttpGet]
        public IActionResult GetUsers()
        {
            var connectionString = _configuration.GetConnectionString("PostgresConnection");
            var result = new List<object>();

            using (var conn = new NpgsqlConnection(connectionString))
            {
                conn.Open();
                string sql = @"
                    SELECT 
                        u.user_id,
                        u.name,
                        u.username,
                        u.email,
                        '' AS password,
                        u.role,
                        u.created_at,
                        u.updated_at,
                        cu.name AS created_by,
                        uu.name AS updated_by
                    FROM public.users u
                    LEFT JOIN public.users cu ON u.created_by = cu.user_id
                    LEFT JOIN public.users uu ON u.updated_by = uu.user_id
                    ORDER BY u.user_id";

                using (var cmd = new NpgsqlCommand(sql, conn))
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        result.Add(new
                        {
                            user_id = reader["user_id"],
                            name = reader["name"],
                            username = reader["username"],
                            email = reader["email"],
                            password = reader["password"],
                            role = reader["role"],
                            created_at = reader["created_at"],
                            updated_at = reader["updated_at"],
                            created_by = reader["created_by"],
                            updated_by = reader["updated_by"]
                        });
                    }
                }
            }

            return Json(result);
        }

        [HttpGet]
        public IActionResult GetUser(string id)
        {
            var connectionString = _configuration.GetConnectionString("PostgresConnection");
            using var conn = new NpgsqlConnection(connectionString);
            conn.Open();

            using var cmd = new NpgsqlCommand("SELECT user_id, name, username, role, email FROM public.users WHERE user_id = @id", conn);
            cmd.Parameters.AddWithValue("id", id);

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                return Json(new
                {
                    user_id = reader["user_id"],
                    name = reader["name"],
                    username = reader["username"],
                    role = reader["role"],
                    email = reader["email"]
                });
            }
            return NotFound();
        }

        [HttpPost]
        public IActionResult InsertUser([FromBody] dynamic model)
        {
            try
            {
                string name = model.GetProperty("name").GetString();
                string role = model.GetProperty("role").GetString();
                string username = model.GetProperty("username").GetString();
                string password = model.GetProperty("password").GetString();
                string email = model.GetProperty("email").GetString();

                using var conn = new NpgsqlConnection(_configuration.GetConnectionString("PostgresConnection"));
                conn.Open();

                using var cmdCheck = new NpgsqlCommand("SELECT COUNT(*) FROM public.users WHERE username = @username", conn);
                cmdCheck.Parameters.AddWithValue("username", username);
                int exists = Convert.ToInt32(cmdCheck.ExecuteScalar());
                if (exists > 0)
                    return BadRequest("Username already used by another user.");

                int lastIdNumber = 0;
                using (var cmdLast = new NpgsqlCommand("SELECT user_id FROM public.users ORDER BY user_id DESC LIMIT 1", conn))
                {
                    var result = cmdLast.ExecuteScalar();
                    if (result != null)
                    {
                        string lastId = result.ToString();
                        if (lastId.Length >= 3)
                        {
                            int.TryParse(lastId.Substring(3), out lastIdNumber);
                        }
                    }
                }
                string newUserId = $"USR{(lastIdNumber + 1).ToString("D4")}";

                using var cmdInsert = new NpgsqlCommand(@"
    INSERT INTO public.users 
        (user_id, name, role, username, email, password, created_at, created_by)
    VALUES 
        (@user_id, @name, @role, @username, @email, @password, NOW(), @created_by)", conn);

                cmdInsert.Parameters.AddWithValue("user_id", newUserId);
                cmdInsert.Parameters.AddWithValue("name", name);
                cmdInsert.Parameters.AddWithValue("role", role);
                cmdInsert.Parameters.AddWithValue("username", username);
                cmdInsert.Parameters.AddWithValue("email", email);
                cmdInsert.Parameters.AddWithValue("password", password);
                cmdInsert.Parameters.AddWithValue("created_by", "USR0000");

                cmdInsert.ExecuteNonQuery();
                return Ok(new { success = true });
            }
            catch (Exception ex)
            {
                return StatusCode(500, ex.Message);
            }
        }

        [HttpPost]
        public IActionResult UpdateUser([FromBody] dynamic model)
        {
            try
            {
                string userId = model.GetProperty("user_id").GetString();
                string name = model.GetProperty("name").GetString();
                string role = model.GetProperty("role").GetString();
                string username = model.GetProperty("username").GetString();
                string password = model.GetProperty("password").GetString();
                string email = model.GetProperty("email").GetString();

                using var conn = new NpgsqlConnection(_configuration.GetConnectionString("PostgresConnection"));
                conn.Open();

                using var cmdCheck = new NpgsqlCommand("SELECT COUNT(*) FROM public.users WHERE username = @username AND user_id <> @userId", conn);
                cmdCheck.Parameters.AddWithValue("username", username);
                cmdCheck.Parameters.AddWithValue("userId", userId);
                int exists = Convert.ToInt32(cmdCheck.ExecuteScalar());
                if (exists > 0)
                    return BadRequest("Username already exists for another user.");

                string sql = @"UPDATE public.users
                       SET name = @name,
                           role = @role,
                           username = @username,
                           email = @email,
                           updated_at = NOW(),
                           updated_by = @updated_by";

                if (!string.IsNullOrWhiteSpace(password))
                {
                    sql += ", password = @password";
                }

                sql += " WHERE user_id = @user_id";

                using var cmdUpdate = new NpgsqlCommand(sql, conn);
                cmdUpdate.Parameters.AddWithValue("name", name);
                cmdUpdate.Parameters.AddWithValue("role", role);
                cmdUpdate.Parameters.AddWithValue("username", username);
                cmdUpdate.Parameters.AddWithValue("user_id", userId);
                cmdUpdate.Parameters.AddWithValue("updated_by", "USR0000");
                cmdUpdate.Parameters.AddWithValue("email", email);

                if (!string.IsNullOrWhiteSpace(password))
                    cmdUpdate.Parameters.AddWithValue("password", password);

                int rowsAffected = cmdUpdate.ExecuteNonQuery();
                if (rowsAffected == 0)
                    return NotFound("User not found.");

                return Ok(new { success = true });
            }
            catch (Exception ex)
            {
                return StatusCode(500, ex.Message);
            }
        }

        [HttpPost]
        public IActionResult DeleteUser([FromBody] JsonElement data)
        {
            try
            {
                string userId = data.GetProperty("user_id").GetString();

                using var conn = new NpgsqlConnection(_configuration.GetConnectionString("PostgresConnection"));
                conn.Open();

                using var cmdDelete = new NpgsqlCommand("DELETE FROM public.users WHERE user_id = @userId", conn);
                cmdDelete.Parameters.AddWithValue("userId", userId);
                int rowsAffected = cmdDelete.ExecuteNonQuery();

                if (rowsAffected > 0)
                    return Ok(new { success = true });
                else
                    return NotFound("User not found.");
            }
            catch (Exception ex)
            {
                return StatusCode(500, ex.Message);
            }
        }
    }
}