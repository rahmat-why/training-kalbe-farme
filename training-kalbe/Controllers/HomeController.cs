using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using System.Text.Json;

namespace training_kalbe.Controllers
{
    [Authorize]
    public class HomeController : Controller
    {
        private readonly IConfiguration _configuration;

        public HomeController(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        public IActionResult Index()
        {
            return View();
        }

        [HttpGet]
        public IActionResult GetChartData(int? year, int? semester)
        {
            var connectionString = _configuration.GetConnectionString("PostgresConnection");

            var statusCount = new List<object>();
            var totalTrainingSource = new List<object>();
            var costTraining = new List<object>();
            var progressData = new List<object>();
            var progressPercentage = new List<object>();

            // --- SEMESTER DEFAULT ---
            DateTime semesterStart, semesterEnd;

            var today = DateTime.Today;
            int currentYear = today.Year;
            int currentMonth = today.Month;

            int selectedYear = year ?? currentYear;
            int selectedSemester = semester ?? ((currentMonth >= 12 || currentMonth <= 5) ? 1 : 2);

            if (selectedSemester == 1)
            {
                semesterStart = new DateTime(selectedYear, 2, 1);
                semesterEnd = new DateTime(selectedYear, 7, 31);
            }
            else
            {
                semesterStart = new DateTime(selectedYear, 8, 1);
                semesterEnd = new DateTime(selectedYear+1, 1, 30);
            }

            using var conn = new NpgsqlConnection(connectionString);
            conn.Open();

            // --- STATUS COUNT (FILTER BY SEMESTER) ---
            const string sqlStatus = @"
SELECT t.status,
       COUNT(p->>'nrp') AS count
FROM public.trainings t,
     jsonb_array_elements(t.participant::jsonb) p
WHERE t.status IN ('DRAFT', 'APPROVED')
  AND t.training_date::date BETWEEN @start AND @end
GROUP BY t.status";

            using (var cmd = new NpgsqlCommand(sqlStatus, conn))
            {
                cmd.Parameters.AddWithValue("start", semesterStart);
                cmd.Parameters.AddWithValue("end", semesterEnd);

                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        statusCount.Add(new
                        {
                            status = reader["status"].ToString(),
                            count = Convert.ToInt32(reader["count"])
                        });
                    }
                }
            }

            // --- NOT YET (FILTER BY SEMESTER) ---
            const string sqlNotYet = @"
SELECT COUNT(*) 
FROM public.employees e
WHERE NOT EXISTS (
    SELECT 1 
    FROM public.trainings t,
         jsonb_array_elements(t.participant::jsonb) AS p
    WHERE p->>'nrp' = e.nrp
      AND t.training_date::date BETWEEN @start AND @end
);";

            using (var cmd = new NpgsqlCommand(sqlNotYet, conn))
            {
                cmd.Parameters.AddWithValue("start", semesterStart);
                cmd.Parameters.AddWithValue("end", semesterEnd);

                int notYetCount = Convert.ToInt32(cmd.ExecuteScalar());
                statusCount.Add(new { status = "NOT YET", count = notYetCount });
            }

            // --- TRAINING SOURCE (FILTER BY SEMESTER) ---
            const string sqlSource = @"
SELECT t.source,
       COUNT(p->>'nrp') AS count
FROM public.trainings t,
     jsonb_array_elements(t.participant::jsonb) p
WHERE t.training_date::date BETWEEN @start AND @end
GROUP BY t.source";

            using (var cmd = new NpgsqlCommand(sqlSource, conn))
            {
                cmd.Parameters.AddWithValue("start", semesterStart);
                cmd.Parameters.AddWithValue("end", semesterEnd);

                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        totalTrainingSource.Add(new
                        {
                            source = reader["source"].ToString(),
                            count = Convert.ToInt32(reader["count"])
                        });
                    }
                }
            }

            // --- COST TRAINING (FILTER BY SEMESTER) ---
            const string sqlCost = @"
SELECT source,
       SUM(CAST(rec->>'price' AS NUMERIC)) as total
FROM public.trainings,
     jsonb_array_elements(recommendation::jsonb) rec
WHERE training_date::date BETWEEN @start AND @end
GROUP BY source";

            using (var cmd = new NpgsqlCommand(sqlCost, conn))
            {
                cmd.Parameters.AddWithValue("start", semesterStart);
                cmd.Parameters.AddWithValue("end", semesterEnd);

                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        costTraining.Add(new
                        {
                            source = reader["source"].ToString(),
                            total = Convert.ToDecimal(reader["total"])
                        });
                    }
                }
            }

            // --- PROGRESS DATA (FILTER BY SEMESTER) ---
            const string sqlProgress = @"
WITH months AS (
    SELECT (generate_series(
        date_trunc('month', @start::date),
        date_trunc('month', @end::date),
        interval '1 month'
    ) + interval '7 hour')::timestamp AS month_start
),
raw AS (
    SELECT t.source,
           (date_trunc('month', (p->>'progress_date')::date) + interval '7 hour')::timestamp as month_start,
           SUM(COALESCE(NULLIF(p->>'total_progress','')::int, 0)) as total_prog
    FROM public.trainings t,
         jsonb_array_elements(t.progress::jsonb) p
    WHERE (p->>'progress_date')::date BETWEEN @start AND @end
    GROUP BY t.source, month_start
)
SELECT m.month_start, s.source, 
       COALESCE(r.total_prog, 0) as total_prog
FROM months m
CROSS JOIN (SELECT DISTINCT source FROM public.trainings) s
LEFT JOIN raw r 
       ON r.month_start = m.month_start 
      AND r.source = s.source
ORDER BY m.month_start, s.source";

            Console.WriteLine($"Semester Start: {semesterStart}, Semester End: {semesterEnd}");

            using (var cmd = new NpgsqlCommand(sqlProgress, conn))
            {
                cmd.Parameters.AddWithValue("start", semesterStart);
                cmd.Parameters.AddWithValue("end", semesterEnd);

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    progressData.Add(new
                    {
                        source = reader["source"].ToString(),
                        month = Convert.ToDateTime(reader["month_start"]).ToString("yyyy-MM"),
                        totalProg = Convert.ToInt32(reader["total_prog"])
                    });
                }
            }

            // --- PROGRESS PERCENTAGE (FILTER BY SEMESTER) ---
            const string sqlProgressPercentage = @"
WITH targets AS (
    SELECT 
        t.source,
        SUM(
            CASE 
                WHEN t.source = 'UDEMY' 
                    THEN COALESCE((t.decision->'choice'->>'total_hours')::numeric, 0)
                WHEN t.source = 'VENDOR' 
                    THEN COALESCE((t.decision->'choice'->>'total_days')::numeric, 0)
                ELSE 0
            END
        ) AS total_target
    FROM public.trainings t
    WHERE t.decision IS NOT NULL
      AND t.training_date::date BETWEEN @start AND @end
    GROUP BY t.source
),
progress_sum AS (
    SELECT t.source,
           SUM(COALESCE(NULLIF(p->>'total_progress','')::int, 0)) AS total_prog
    FROM public.trainings t,
         jsonb_array_elements(t.progress::jsonb) p
    WHERE (p->>'progress_date')::date BETWEEN @start AND @end
    GROUP BY t.source
)
SELECT tar.source,
       COALESCE(pro.total_prog, 0) AS total_prog,
       tar.total_target,
       CASE 
           WHEN tar.total_target > 0 
           THEN ROUND((COALESCE(pro.total_prog, 0)::decimal / tar.total_target) * 100, 2)
           ELSE 0 
       END AS percentage
FROM targets tar
LEFT JOIN progress_sum pro ON pro.source = tar.source";

            using (var cmd = new NpgsqlCommand(sqlProgressPercentage, conn))
            {
                cmd.Parameters.AddWithValue("start", semesterStart);
                cmd.Parameters.AddWithValue("end", semesterEnd);

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    progressPercentage.Add(new
                    {
                        source = reader["source"].ToString(),
                        percentage = Convert.ToDecimal(reader["percentage"]),
                        target = Convert.ToDecimal(reader["total_target"]),
                        actual = Convert.ToDecimal(reader["total_prog"])
                    });
                }
            }

            return Json(new
            {
                statusCount,
                totalTrainingSource,
                costTraining,
                progressData,
                progressPercentage
            });
        }
    }
}