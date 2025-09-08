using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using System.Data;
using System.Reflection;
using System.Text.Json;
using training_kalbe.Models;

namespace training_kalbe.Controllers
{
    [Authorize]
    public class DepartmentController : Controller
    {
        private readonly IConfiguration _configuration;

        public DepartmentController(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        public IActionResult Index()
        {
            return View();
        }

        [HttpGet]
        public IActionResult GetDepartments()
        {
            var connectionString = _configuration.GetConnectionString("PostgresConnection");
            var result = new List<object>();

            using (var conn = new NpgsqlConnection(connectionString))
            {
                conn.Open();
                string sql = @"
            SELECT 
                d.department_id,
                d.name AS department_name,
                d.created_at,
                d.updated_at,
                u1.name AS created_by,
                u2.name AS updated_by
            FROM departments d
            LEFT JOIN users u1 ON d.created_by = u1.user_id
            LEFT JOIN users u2 ON d.updated_by = u2.user_id
            ORDER BY d.department_id";

                using (var cmd = new NpgsqlCommand(sql, conn))
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        result.Add(new
                        {
                            department_id = reader["department_id"],
                            department_name = reader["department_name"],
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

        [HttpPost]
        public IActionResult InsertDepartment([FromBody] DepartmentModel model)
        {
            try
            {
                var connString = _configuration.GetConnectionString("PostgresConnection");
                using var conn = new Npgsql.NpgsqlConnection(connString);
                conn.Open();

                using var cmdCheck = new Npgsql.NpgsqlCommand(
                    "SELECT COUNT(*) FROM public.departments WHERE name = @name", conn);
                cmdCheck.Parameters.AddWithValue("name", model.department_name.Trim());
                int exists = Convert.ToInt32(cmdCheck.ExecuteScalar());

                if (exists > 0)
                {
                    return BadRequest($"Department name '{model.department_name}' already exists.");
                }

                string lastId = null;
                using (var cmdLast = new Npgsql.NpgsqlCommand("SELECT department_id FROM public.departments ORDER BY department_id DESC LIMIT 1", conn))
                {
                    lastId = cmdLast.ExecuteScalar() as string;
                }

                int nextNum = 1;
                if (!string.IsNullOrEmpty(lastId) && lastId.StartsWith("DPT"))
                {
                    nextNum = int.Parse(lastId.Substring(3)) + 1;
                }
                string newDeptId = $"DPT{nextNum.ToString("D4")}";

                using var cmd = new Npgsql.NpgsqlCommand(@"
            INSERT INTO public.departments (department_id, name, created_at, created_by)
            VALUES (@id, @name, NOW(), @createdBy)
        ", conn);

                cmd.Parameters.AddWithValue("id", newDeptId);
                cmd.Parameters.AddWithValue("name", model.department_name);
                cmd.Parameters.AddWithValue("createdBy", "USR0000");

                cmd.ExecuteNonQuery();

                return Ok(new { success = true, department_id = newDeptId });
            }
            catch (Exception ex)
            {
                return StatusCode(500, ex.Message);
            }
        }

        [HttpPost]
        public IActionResult UpdateDepartment([FromBody] DepartmentModel model)
        {
            try
            {
                var connString = _configuration.GetConnectionString("PostgresConnection");
                using var conn = new Npgsql.NpgsqlConnection(connString);
                conn.Open();

                using var cmdCheck = new Npgsql.NpgsqlCommand(@"
            SELECT COUNT(*) 
            FROM public.departments 
            WHERE name = @name AND department_id <> @id
        ", conn);
                cmdCheck.Parameters.AddWithValue("name", model.department_name.Trim());
                cmdCheck.Parameters.AddWithValue("id", model.department_id);
                int exists = Convert.ToInt32(cmdCheck.ExecuteScalar());

                if (exists > 0)
                {
                    return BadRequest($"Department name '{model.department_name}' already exists.");
                }

                using var cmd = new Npgsql.NpgsqlCommand(@"
            UPDATE public.departments
            SET name = @name,
                updated_at = NOW(),
                updated_by = @updatedBy
            WHERE department_id = @id
        ", conn);

                cmd.Parameters.AddWithValue("id", model.department_id);
                cmd.Parameters.AddWithValue("name", model.department_name);
                cmd.Parameters.AddWithValue("updatedBy", "USR0000");

                cmd.ExecuteNonQuery();
                return Ok(new { success = true });
            }
            catch (Exception ex)
            {
                return StatusCode(500, ex.Message);
            }
        }

        [HttpPost]
        public IActionResult DeleteDepartment([FromBody] JsonElement data)
        {
            try
            {
                string deptId = data.GetProperty("id").GetString();

                using var conn = new Npgsql.NpgsqlConnection(_configuration.GetConnectionString("PostgresConnection"));
                conn.Open();

                using var cmdCheck = new Npgsql.NpgsqlCommand(@"
                    SELECT COUNT(*) 
                    FROM public.employees 
                    WHERE department_id = @id
                ", conn);
                cmdCheck.Parameters.AddWithValue("id", deptId);
                int count = Convert.ToInt32(cmdCheck.ExecuteScalar());

                if (count > 0)
                {
                    return BadRequest($"Cannot delete department because it is used by {count} employee(s).");
                }

                using var cmd = new Npgsql.NpgsqlCommand("DELETE FROM public.departments WHERE department_id = @id", conn);
                cmd.Parameters.AddWithValue("id", deptId);
                cmd.ExecuteNonQuery();

                return Ok(new { success = true });
            }
            catch (Exception ex)
            {
                return StatusCode(500, ex.Message);
            }
        }
    }
}
