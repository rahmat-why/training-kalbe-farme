using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using System.Data;
using System.Text.Json;
using training_kalbe.Models;

namespace training_kalbe.Controllers
{
    [Authorize]
    public class EmployeeController : Controller
    {
        private readonly IConfiguration _configuration;

        public EmployeeController(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        public IActionResult Index()
        {
            return View();
        }

        [HttpGet]
        public IActionResult GetEmployees()
        {
            var connectionString = _configuration.GetConnectionString("PostgresConnection");
            var result = new List<object>();

            using (var conn = new NpgsqlConnection(connectionString))
            {
                conn.Open();
                string sql = @"
                SELECT 
                    e.nrp,
                    e.name AS employee_name,
                    d.name AS department_name,
                    e.level,
                    e.email,
                    e.created_at,
                    e.updated_at,
                    u1.name AS created_by,
                    u2.name AS updated_by
                FROM employees e
                LEFT JOIN departments d ON e.department_id = d.department_id
                LEFT JOIN users u1 ON e.created_by = u1.user_id
                LEFT JOIN users u2 ON e.updated_by = u2.user_id
                ORDER BY e.nrp";

                using (var cmd = new NpgsqlCommand(sql, conn))
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        result.Add(new
                        {
                            nrp = reader["nrp"],
                            employee_name = reader["employee_name"],
                            department_name = reader["department_name"],
                            email = reader["email"],
                            level = reader["level"],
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
        public IActionResult GetEmployee(string id)
        {
            var connString = _configuration.GetConnectionString("PostgresConnection");
            using var conn = new NpgsqlConnection(connString);
            conn.Open();

            string sql = @"SELECT nrp, name AS employee_name, email, department_id, level 
                   FROM employees WHERE nrp = @nrp";

            using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("nrp", id);

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                return Json(new
                {
                    nrp = reader["nrp"],
                    employee_name = reader["employee_name"],
                    email = reader["email"],
                    department_id = reader["department_id"],
                    level = reader["level"]
                });
            }
            return Json(null);
        }

        [HttpPost]
        public IActionResult InsertEmployee([FromBody] EmployeeModel model)
        {
            var connString = _configuration.GetConnectionString("PostgresConnection");
            using var conn = new NpgsqlConnection(connString);
            conn.Open();

            using var cmdCheck = new NpgsqlCommand(@"
        SELECT COUNT(*) 
        FROM employees 
        WHERE email = @email
    ", conn);
            cmdCheck.Parameters.AddWithValue("email", model.Email);

            var exists = (long)cmdCheck.ExecuteScalar();
            if (exists > 0)
            {
                return BadRequest("Email already used by another employee.");
            }

            int lastNrp = 0;
            using (var cmdLast = new NpgsqlCommand("SELECT nrp FROM employees ORDER BY nrp::int DESC LIMIT 1", conn))
            {
                var result = cmdLast.ExecuteScalar();
                if (result != null)
                {
                    int.TryParse(result.ToString(), out lastNrp);
                }
            }

            int nextNrp = lastNrp + 1;
            string newNrp = nextNrp.ToString("D5");

            using var cmdInsert = new NpgsqlCommand(@"
        INSERT INTO employees (nrp, name, email, department_id, level, created_at, created_by)
        VALUES (@nrp, @name, @email, @dept, @level, NOW(), @createdBy)
    ", conn);

            cmdInsert.Parameters.AddWithValue("nrp", newNrp);
            cmdInsert.Parameters.AddWithValue("name", model.EmployeeName.Trim());
            cmdInsert.Parameters.AddWithValue("email", model.Email.Trim());
            cmdInsert.Parameters.AddWithValue("dept", model.DepartmentId);
            cmdInsert.Parameters.AddWithValue("level", model.Level.Trim());
            cmdInsert.Parameters.AddWithValue("createdBy", "USR0000");

            cmdInsert.ExecuteNonQuery();

            return Ok(new { success = true, nrp = newNrp });
        }

        [HttpPost]
        public IActionResult UpdateEmployee([FromBody] EmployeeModel model)
        {
            var connString = _configuration.GetConnectionString("PostgresConnection");
            using var conn = new NpgsqlConnection(connString);
            conn.Open();

            // Check if email already exists for a different NRP
            using var cmdCheck = new NpgsqlCommand(@"
        SELECT COUNT(*) 
        FROM employees 
        WHERE email = @email AND nrp <> @nrp
    ", conn);
            cmdCheck.Parameters.AddWithValue("email", model.Email);
            cmdCheck.Parameters.AddWithValue("nrp", model.NRP);

            var exists = (long)cmdCheck.ExecuteScalar();
            if (exists > 0)
            {
                return BadRequest("Email already used by another employee.");
            }

            using var cmdUpdate = new NpgsqlCommand(@"
                UPDATE employees
                SET name = @name,
                    email = @email,
                    department_id = @dept,
                    level = @level,
                    updated_at = NOW(),
                    updated_by = @updatedBy
                WHERE nrp = @nrp
            ", conn);

            cmdUpdate.Parameters.AddWithValue("name", model.EmployeeName.Trim());
            cmdUpdate.Parameters.AddWithValue("email", model.Email.Trim());
            cmdUpdate.Parameters.AddWithValue("dept", model.DepartmentId);
            cmdUpdate.Parameters.AddWithValue("level", model.Level ?? "");
            cmdUpdate.Parameters.AddWithValue("updatedBy", "USR0000");
            cmdUpdate.Parameters.AddWithValue("nrp", model.NRP);

            int rowsAffected = cmdUpdate.ExecuteNonQuery();
            if (rowsAffected == 0)
                return NotFound($"Employee with NRP '{model.NRP}' not found.");

            return Ok(new { success = true });
        }

        [HttpPost]
        public IActionResult DeleteEmployee([FromBody] JsonElement data)
        {
            try
            {
                string nrp = data.TryGetProperty("nrp", out JsonElement nrpElement)
                    ? nrpElement.ValueKind == JsonValueKind.Number
                        ? nrpElement.GetInt32().ToString()
                        : nrpElement.GetString()
                    : null;

                using var conn = new Npgsql.NpgsqlConnection(_configuration.GetConnectionString("PostgresConnection"));
                conn.Open();

                using var cmdCheck = new Npgsql.NpgsqlCommand(@"
            SELECT COUNT(*) 
            FROM public.trainings t
            WHERE EXISTS (
                SELECT 1 
                FROM jsonb_array_elements(t.participant::jsonb) elem
                WHERE elem->>'nrp' = @nrp
            )
        ", conn);
                cmdCheck.Parameters.AddWithValue("nrp", nrp);

                int count = Convert.ToInt32(cmdCheck.ExecuteScalar());
                if (count > 0)
                {
                    return BadRequest($"Cannot delete employee because it is used in {count} training(s).");
                }

                using var cmdDelete = new Npgsql.NpgsqlCommand("DELETE FROM public.employees WHERE nrp = @nrp", conn);
                cmdDelete.Parameters.AddWithValue("nrp", nrp);
                int rowsAffected = cmdDelete.ExecuteNonQuery();

                if (rowsAffected > 0)
                    return Ok(new { success = true });
                else
                    return NotFound("Employee not found.");
            }
            catch (Exception ex)
            {
                return StatusCode(500, ex.Message);
            }
        }

        [HttpGet]
        public IActionResult GetAll()
        {
            var result = new List<object>();
            using var conn = new NpgsqlConnection(_configuration.GetConnectionString("PostgresConnection"));
            conn.Open();

            using var cmd = new NpgsqlCommand("SELECT nrp, e.department_id, e.name employee_name, email, d.name as department_name FROM public.employees e LEFT JOIN public.departments d ON e.department_id = d.department_id ORDER BY nrp ASC", conn);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                result.Add(new
                {
                    nrp = reader["nrp"],
                    department_id = reader["department_id"],
                    employee_name = reader["employee_name"],
                    email = reader["email"],
                    department_name = reader["department_name"]
                });
            }
            return Json(result);
        }
    }
}
