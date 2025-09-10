using Microsoft.AspNetCore.Mvc;
using Npgsql;
using System.Data;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Dapper;
using MimeKit;
using PdfSharpCore.Drawing;
using PdfSharpCore.Pdf;
using MailKit.Net.Smtp;
using MimeKit;
using Newtonsoft.Json.Linq;
using static Org.BouncyCastle.Math.EC.ECCurve;

namespace training_kalbe.Controllers
{
    [Authorize]
    public class TrainingController : Controller
    {
        private readonly IConfiguration _configuration;

        public TrainingController(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        public IActionResult Index()
        {
            return View();
        }

        [HttpGet]
        public IActionResult GetTrainings(int? year, int? semester)
        {
            var connectionString = _configuration.GetConnectionString("PostgresConnection");
            var result = new List<object>();

            using (var conn = new NpgsqlConnection(connectionString))
            {
                conn.Open();

                string sql = @"
            SELECT 
                t.training_id,
                t.source,
                t.title,
                t.status,
                t.recommendation,
                t.decision,
                t.finish_at,
                t.created_at,
                t.updated_at,
                u1.name AS created_by,
                u2.name AS updated_by,
                t.training_date,
                COALESCE(
                    jsonb_agg(
                        DISTINCT jsonb_build_object(
                            'nrp', e.nrp,
                            'name', e.name,
                            'department_id', e.department_id
                        )
                    ) FILTER (WHERE e.nrp IS NOT NULL), '[]'
                ) AS participants
            FROM trainings t
            LEFT JOIN users u1 ON t.created_by = u1.user_id
            LEFT JOIN users u2 ON t.updated_by = u2.user_id
            LEFT JOIN LATERAL jsonb_array_elements(t.participant::jsonb) AS p(elem) ON TRUE
            LEFT JOIN employees e ON e.nrp = (p.elem->>'nrp')
            WHERE 1=1 ";

                if (year.HasValue)
                {
                    sql += " AND EXTRACT(YEAR FROM t.training_date) = @year ";
                }

                if (semester.HasValue)
                {
                    if (semester == 1)
                    {
                        sql += " AND EXTRACT(MONTH FROM t.training_date) BETWEEN 1 AND 6 ";
                    }
                    else if (semester == 2)
                    {
                        sql += " AND EXTRACT(MONTH FROM t.training_date) BETWEEN 7 AND 12 ";
                    }
                }

                sql += @"
            GROUP BY 
                t.training_id, t.source, t.title, t.status, 
                t.recommendation, t.finish_at, 
                t.created_at, t.updated_at, 
                u1.name, u2.name, 
                t.training_date
            ORDER BY t.title ASC";

                using (var cmd = new NpgsqlCommand(sql, conn))
                {
                    if (year.HasValue)
                        cmd.Parameters.AddWithValue("@year", year.Value);

                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            result.Add(new
                            {
                                training_id = reader["training_id"],
                                training_date = reader["training_date"],
                                source = reader["source"],
                                title = reader["title"],
                                status = reader["status"],
                                participants = reader["participants"],
                                recommendation = reader["recommendation"],
                                decision = reader["decision"],
                                finish_at = reader["finish_at"],
                                created_at = reader["created_at"],
                                updated_at = reader["updated_at"],
                                created_by = reader["created_by"],
                                updated_by = reader["updated_by"]
                            });
                        }
                    }
                }
            }

            return Json(result);
        }

        public IActionResult Progress(string trainingId)
        {
            ViewBag.TrainingId = trainingId;
            return View();
        }

        [HttpGet]
        public IActionResult GetProgress(string trainingId)
        {
            var connectionString = _configuration.GetConnectionString("PostgresConnection");
            var result = new List<object>();

            using (var conn = new NpgsqlConnection(connectionString))
            {
                conn.Open();

                string sql = @"SELECT source, progress FROM trainings WHERE training_id = @trainingId LIMIT 1";
                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("trainingId", trainingId);

                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    string source = reader["source"]?.ToString()?.ToUpper() ?? "UDEMY";
                    string progressJson = reader["progress"]?.ToString() ?? "[]";

                    List<dynamic> progressList;
                    try
                    {
                        progressList = Newtonsoft.Json.JsonConvert.DeserializeObject<List<dynamic>>(progressJson) ?? new List<dynamic>();
                    }
                    catch
                    {
                        progressList = new List<dynamic>();
                    }

                    foreach (var p in progressList)
                    {
                        string date = p?.date ?? p?.progress_date;
                        double progressValue = 0;
                        string attachment = p?.attachment ?? null;

                        try
                        {
                            if (p?.progress != null)
                                progressValue = Convert.ToDouble(p.progress);
                            else if (p?.total_progress != null)
                                progressValue = Convert.ToDouble(p.total_progress);
                        }
                        catch { progressValue = 0; }

                        if (!string.IsNullOrEmpty(date))
                        {
                            result.Add(new
                            {
                                date = date,
                                progress = progressValue,
                                type = source == "VENDOR" ? "day" : "hour",
                                attachment = attachment
                            });
                        }
                    }
                }
            }

            return Json(result);
        }

        [HttpGet]
        public IActionResult GetSummaryProgress(string trainingId)
        {
            var connectionString = _configuration.GetConnectionString("PostgresConnection");
            using var conn = new NpgsqlConnection(connectionString);
            conn.Open();

            string sql = @"SELECT title, source, progress, decision, participant FROM trainings WHERE training_id = @trainingId LIMIT 1";
            using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("trainingId", trainingId);

            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
            {
                return Json(new
                {
                    trainingId,
                    title = "",
                    participants = new List<object>(),
                    total_progress = 0,
                    total_target = 0,
                    type = "hour"
                });
            }

            string title = reader["title"]?.ToString() ?? "";
            string source = reader["source"]?.ToString()?.ToUpper() ?? "UDEMY";
            string progressJson = reader["progress"]?.ToString() ?? "[]";
            string decisionJson = reader["decision"]?.ToString() ?? "{}";
            string participantJson = reader["participant"]?.ToString() ?? "[]";

            double totalProgress = 0;
            double totalTarget = 0;

            try
            {
                var progressList = Newtonsoft.Json.JsonConvert.DeserializeObject<List<dynamic>>(progressJson) ?? new List<dynamic>();
                foreach (var p in progressList)
                {
                    if (p.progress != null)
                        totalProgress += Convert.ToDouble(p.progress);
                    else if (p.total_progress != null)
                        totalProgress += Convert.ToDouble(p.total_progress);
                }

                var decisionObj = Newtonsoft.Json.JsonConvert.DeserializeObject<dynamic>(decisionJson);
                if (decisionObj?.choice != null)
                {
                    var choice = decisionObj.choice;
                    if (source == "VENDOR")
                        totalTarget = choice.total_days != null ? Convert.ToDouble(choice.total_days) : 0;
                    else
                        totalTarget = choice.total_hours != null ? Convert.ToDouble(choice.total_hours) : 0;
                }
            }
            catch
            {
                totalProgress = 0;
                totalTarget = 0;
            }

            List<object> participantsList = new List<object>();
            try
            {
                var participants = Newtonsoft.Json.JsonConvert.DeserializeObject<List<dynamic>>(participantJson);
                if (participants != null)
                {
                    foreach (var p in participants)
                    {
                        string nrp = p.nrp?.ToString() ?? "";
                        string name = p.name?.ToString() ?? "";

                        participantsList.Add(new { nrp, name });
                    }
                }
            }
            catch
            {
                participantsList = new List<object>();
            }

            return Json(new
            {
                trainingId,
                title,
                participants = participantsList,
                total_progress = totalProgress,
                total_target = totalTarget,
                type = source == "VENDOR" ? "day" : "hour"
            });
        }

        [HttpPost]
        public IActionResult InsertTraining([FromBody] JsonElement model)
        {
            try
            {
                string source = model.GetProperty("source").GetString();
                string title = model.GetProperty("title").GetString();
                int semester = model.GetProperty("semester").GetInt32();
                int year = model.GetProperty("year").GetInt32();

                string participantJson = model.GetProperty("participant").ToString();
                var participants = JsonSerializer.Deserialize<List<Dictionary<string, string>>>(participantJson);

                DateTime semesterStart = semester == 1
                    ? new DateTime(year, 1, 1)
                    : new DateTime(year, 7, 1);

                DateTime semesterEnd = semester == 1
                    ? new DateTime(year, 6, 30)
                    : new DateTime(year, 12, 31);

                using var conn = new NpgsqlConnection(_configuration.GetConnectionString("PostgresConnection"));
                conn.Open();

                foreach (var p in participants)
                {
                    string nrp = p.ContainsKey("nrp") ? p["nrp"] : "";

                    using var cmdCheck = new NpgsqlCommand(@"
                SELECT COUNT(*)
                FROM public.trainings
                WHERE training_date BETWEEN @semesterStart AND @semesterEnd
                  AND participant::text LIKE '%' || @nrp || '%'
            ", conn);

                    cmdCheck.Parameters.AddWithValue("semesterStart", semesterStart);
                    cmdCheck.Parameters.AddWithValue("semesterEnd", semesterEnd);
                    cmdCheck.Parameters.AddWithValue("nrp", nrp);

                    int exists = Convert.ToInt32(cmdCheck.ExecuteScalar());
                    if (exists > 0)
                    {
                        return BadRequest($"Participant already registered in semester {semester} {year}");
                    }
                }

                int lastIdNumber = 0;
                using (var cmdLast = new NpgsqlCommand("SELECT training_id FROM public.trainings ORDER BY training_id DESC LIMIT 1", conn))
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
                string newTrainingId = $"TRN{(lastIdNumber + 1).ToString("D4")}";

                using (var cmdInsert = new NpgsqlCommand(@"
            INSERT INTO public.trainings 
            (training_id, source, title, training_date, participant, created_at, created_by, status)
            VALUES (@training_id, @source, @title, @training_date, @participant, NOW(), @created_by, @status)
        ", conn))
                {
                    cmdInsert.Parameters.AddWithValue("training_id", newTrainingId);
                    cmdInsert.Parameters.AddWithValue("source", source);
                    cmdInsert.Parameters.AddWithValue("title", title);
                    cmdInsert.Parameters.AddWithValue("training_date", DateTime.Today);
                    cmdInsert.Parameters.AddWithValue("participant", NpgsqlTypes.NpgsqlDbType.Jsonb, participantJson);
                    cmdInsert.Parameters.AddWithValue("created_by", "USR0000");
                    cmdInsert.Parameters.AddWithValue("status", "DRAFT");

                    cmdInsert.ExecuteNonQuery();
                }

                return Ok(new { success = true, training_id = newTrainingId });
            }
            catch (Exception ex)
            {
                return StatusCode(500, ex.Message);
            }
        }

        [HttpDelete]
        public IActionResult Delete(string id)
        {
            var connectionString = _configuration.GetConnectionString("PostgresConnection");

            using (var conn = new NpgsqlConnection(connectionString))
            {
                conn.Open();

                string checkSql = "SELECT status FROM trainings WHERE training_id = @id";
                using (var checkCmd = new NpgsqlCommand(checkSql, conn))
                {
                    checkCmd.Parameters.AddWithValue("id", id);
                    var status = checkCmd.ExecuteScalar()?.ToString();

                    if (!status.Equals("DRAFT", StringComparison.OrdinalIgnoreCase))
                    {
                        return BadRequest($"Delete failed. Training already running.");
                    }
                }

                string sql = "DELETE FROM trainings WHERE training_id = @id";
                using (var cmd = new NpgsqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("id", id);

                    int affected = cmd.ExecuteNonQuery();

                    if (affected > 0)
                        return Json(new { success = true });
                    else
                        return Json(new { success = false, message = "Delete failed." });
                }
            }
        }

        [HttpPost]
        public async Task<IActionResult> Approve(IFormCollection form)
        {
            try
            {
                string trainingId = form["training_id"];
                string decision = form["decision"];
                string choiceJson = form["choice"];

                var choiceDict = new Dictionary<string, object>();
                if (!string.IsNullOrEmpty(choiceJson))
                {
                    choiceDict = JsonSerializer.Deserialize<Dictionary<string, object>>(choiceJson);
                }

                var file = form.Files.FirstOrDefault();
                if (file != null && file.Length > 0)
                {
                    string folder = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "Approve");
                    if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);

                    string ext = Path.GetExtension(file.FileName);
                    string safeName = Path.GetFileNameWithoutExtension(file.FileName)
                                        .Replace(" ", "_")
                                        .Replace("/", "_");
                    string fileName = $"{trainingId}_{safeName}{ext}";
                    string fullPath = Path.Combine(folder, fileName);

                    using (var stream = new FileStream(fullPath, FileMode.Create))
                    {
                        await file.CopyToAsync(stream);
                    }

                    choiceDict["pitch_deck"] = $"/Approve/{fileName}";
                }

                var decisionDict = new Dictionary<string, object>
        {
            { "decision", decision },
            { "choice", choiceDict }
        };

                string decisionJson = JsonSerializer.Serialize(decisionDict);

                var connectionString = _configuration.GetConnectionString("PostgresConnection");
                using (var conn = new Npgsql.NpgsqlConnection(connectionString))
                {
                    conn.Open();

                    string sql = @"
                UPDATE trainings
                SET status = 'APPROVED',
                    decision = @decision::jsonb,
                    updated_at = NOW()
                WHERE training_id = @id
            ";

                    using (var cmd = new Npgsql.NpgsqlCommand(sql, conn))
                    {
                        cmd.Parameters.AddWithValue("decision", decisionJson);
                        cmd.Parameters.AddWithValue("id", trainingId);

                        int rows = cmd.ExecuteNonQuery();

                        if (rows > 0)
                            return Json(new { success = true });
                        else
                            return Json(new { success = false, message = "Training not found." });
                    }
                }
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> AddProgress(IFormCollection form)
        {
            try
            {
                string trainingId = form["training_id"];
                DateTime progressDate = DateTime.Parse(form["progress_date"]);
                int totalProgress = int.Parse(form["total_progress"]);
                string attachmentPath = null;

                var file = form.Files.FirstOrDefault();
                if (file != null && file.Length > 0)
                {
                    string folder = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "Progress");
                    if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);

                    string ext = Path.GetExtension(file.FileName);
                    string fileName = $"{trainingId}_{progressDate:yyyy-MM-dd}{ext}";
                    string fullPath = Path.Combine(folder, fileName);

                    using (var stream = new FileStream(fullPath, FileMode.Create))
                    {
                        await file.CopyToAsync(stream);
                    }

                    attachmentPath = $"/Progress/{fileName}";
                }

                var connectionString = _configuration.GetConnectionString("PostgresConnection");
                using var conn = new NpgsqlConnection(connectionString);
                conn.Open();

                string selectSql = "SELECT progress FROM trainings WHERE training_id = @id";
                using var selectCmd = new NpgsqlCommand(selectSql, conn);
                selectCmd.Parameters.AddWithValue("id", trainingId);
                string existingJson = selectCmd.ExecuteScalar()?.ToString() ?? "[]";

                var progressList = Newtonsoft.Json.JsonConvert.DeserializeObject<List<dynamic>>(existingJson)
                                   ?? new List<dynamic>();

                if (progressList.Any(p => (p.progress_date ?? p.date)?.ToString() == progressDate.ToString("yyyy-MM-dd")))
                {
                    return BadRequest("Progress for this date already exists.");
                }

                var newProgress = new
                {
                    progress_id = Guid.NewGuid().ToString(),
                    progress_date = progressDate.ToString("yyyy-MM-dd"),
                    total_progress = totalProgress,
                    attachment = attachmentPath
                };

                progressList.Add(newProgress);

                string newJson = Newtonsoft.Json.JsonConvert.SerializeObject(progressList);

                string updateSql = "UPDATE trainings SET progress = @progress WHERE training_id = @id";
                using var updateCmd = new NpgsqlCommand(updateSql, conn);
                updateCmd.Parameters.Add("progress", NpgsqlTypes.NpgsqlDbType.Jsonb).Value = newJson;
                updateCmd.Parameters.AddWithValue("id", trainingId);

                int rows = updateCmd.ExecuteNonQuery();

                return Ok(new { success = rows > 0, message = rows > 0 ? "Saved!" : "Update failed" });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public IActionResult EmailHr([FromBody] EmailHrRequest request)
        {
            var connString = _configuration.GetConnectionString("PostgresConnection");
            using var db = new NpgsqlConnection(connString);

            // --- ambil email HR ---
            var hrEmails = db.Query<string>(@"
        SELECT email 
        FROM public.users 
        WHERE role = 'HR'
    ").ToList();

            if (!hrEmails.Any())
            {
                return Json(new { success = false, message = "No HR emails found in users table." });
            }

            // --- tentukan periode ---
            DateTime? semesterStart = null, semesterEnd = null;
            string semesterLabel;

            if (request.Year.HasValue && request.Semester.HasValue)
            {
                if (request.Semester == 1)
                {
                    semesterStart = new DateTime(request.Year.Value, 1, 1);
                    semesterEnd = new DateTime(request.Year.Value, 6, 30);
                    semesterLabel = $"Semester 1 {request.Year}";
                }
                else
                {
                    semesterStart = new DateTime(request.Year.Value, 7, 1);
                    semesterEnd = new DateTime(request.Year.Value, 12, 31);
                    semesterLabel = $"Semester 2 {request.Year}";
                }
            }
            else
            {
                semesterLabel = $"All Period {DateTime.Now:yyyy}";
            }

            // --- ambil data training ---
            var trainings = db.Query(@"
        SELECT
            e.nrp,
            e.name AS participant_name,
            t.training_id,
            t.title,
            t.source,
            t.status,
            t.training_date,
            CASE
                WHEN t.source ILIKE 'UDEMY' 
                    THEN t.decision::jsonb -> 'choice' ->> 'course_name'
                ELSE t.decision::jsonb -> 'choice' ->> 'vendor_name'
            END AS decision_name,
            CASE
                WHEN t.source ILIKE 'UDEMY'
                    THEN t.decision::jsonb -> 'choice' ->> 'link'
                ELSE NULL
            END AS decision_href,
            t.decision::jsonb -> 'choice' ->> 'price' AS decision_price
        FROM public.employees e
        LEFT JOIN public.trainings t
            LEFT JOIN LATERAL jsonb_array_elements(t.participant::jsonb) AS p(obj) ON TRUE
            ON e.nrp = p.obj->>'nrp'
        WHERE 
            (:semesterStart IS NULL OR t.training_date >= :semesterStart)
            AND (:semesterEnd IS NULL OR t.training_date <= :semesterEnd)
        ORDER BY t.title ASC
    ", new { semesterStart, semesterEnd }).ToList();

            // --- helper local function ---
            string FormatPrice(string raw)
            {
                return decimal.TryParse(raw, out var val)
                    ? "Rp " + val.ToString("N0")
                    : "-";
            }

            string FormatDate(object raw)
            {
                return raw != null
                    ? Convert.ToDateTime(raw).ToString("dd MMM yyyy")
                    : "-";
            }

            // --- generate PDF ---
            string pdfFileName = $"Training_{DateTime.Now:ddMMyyyy}.pdf";
            string pdfPath = Path.Combine(Path.GetTempPath(), pdfFileName);

            using (var document = new PdfDocument())
            {
                var page = document.AddPage();
                page.Orientation = PdfSharpCore.PageOrientation.Landscape;
                var gfx = XGraphics.FromPdfPage(page);

                var font = new XFont("Verdana", 10, XFontStyle.Regular);
                var fontHeader = new XFont("Verdana", 10, XFontStyle.Bold);
                double yPoint = 40, rowHeight = 20, marginTop = 40;

                double[] colWidths = { 180, 100, 120, 120, 100, 100 };
                double tableStartX = (page.Width - colWidths.Sum()) / 2;

                // Title
                gfx.DrawString("Training Report", new XFont("Verdana", 14, XFontStyle.Bold),
                    XBrushes.Black, new XRect(0, yPoint, page.Width, page.Height),
                    XStringFormats.TopCenter);
                yPoint += 30;

                // Headers
                string[] headers = { "Title", "Source", "Participant", "Course", "Price", "Training Date" };
                double x = tableStartX;
                for (int i = 0; i < headers.Length; i++)
                {
                    gfx.DrawRectangle(XPens.Black, x, yPoint, colWidths[i], rowHeight);
                    gfx.DrawString(headers[i], fontHeader, XBrushes.Black,
                        new XRect(x, yPoint, colWidths[i], rowHeight), XStringFormats.Center);
                    x += colWidths[i];
                }
                yPoint += rowHeight;

                foreach (var t in trainings)
                {
                    x = tableStartX;
                    bool rowRed = t.training_id == null ||
                                  (t.status != null && t.status.ToString().ToUpper() != "APPROVED");

                    var rowBrush = rowRed ? XColors.LightCoral : XColors.White;
                    string priceText = FormatPrice(t.decision_price?.ToString());
                    string dateText = FormatDate(t.training_date);

                    string decisionCell = t.decision_name;

                    string[] row = {
                        t.title ?? "-",
                        t.source ?? "-",
                        t.participant_name ?? "-",
                        decisionCell,
                        priceText,
                        dateText
                    };

                    for (int i = 0; i < row.Length; i++)
                    {
                        gfx.DrawRectangle(new XSolidBrush(rowBrush), x, yPoint, colWidths[i], rowHeight);
                        gfx.DrawRectangle(XPens.Black, x, yPoint, colWidths[i], rowHeight);

                        XStringFormat format = (i == 4)
                            ? new XStringFormat { Alignment = XStringAlignment.Far, LineAlignment = XLineAlignment.Near }
                            : XStringFormats.TopLeft;

                        gfx.DrawString(row[i], font, XBrushes.Black,
                            new XRect(x + 4, yPoint + 2, colWidths[i] - 8, rowHeight), format);

                        x += colWidths[i];
                    }

                    yPoint += rowHeight;

                    if (yPoint > page.Height - marginTop - rowHeight)
                    {
                        page = document.AddPage();
                        page.Orientation = PdfSharpCore.PageOrientation.Landscape;
                        gfx = XGraphics.FromPdfPage(page);
                        yPoint = marginTop;
                    }
                }

                document.Save(pdfPath);
            }

            // --- kirim email ---
            var message = new MimeMessage();
            message.From.Add(new MailboxAddress("Training System", "rahmatwhy00@gmail.com"));
            foreach (var email in hrEmails)
                message.To.Add(MailboxAddress.Parse(email));

            message.Subject = $"Training Report - {semesterLabel}";

            var builder = new BodyBuilder();

            // Build HTML table
            var htmlTable = @"
        <table border='1' cellpadding='5' cellspacing='0' 
               style='border-collapse:collapse;font-family:Verdana;font-size:10pt;'>
        <tr>
            <th>Title</th><th>Source</th><th>Participant</th>
            <th>Course</th><th>Price</th><th>Training Date</th>
        </tr>";

            foreach (var t in trainings)
            {
                string priceText = FormatPrice(t.decision_price?.ToString());
                string dateText = FormatDate(t.training_date);

                htmlTable += $@"
            <tr>
                <td>{t.title}</td>
                <td>{t.source ?? "-"}</td>
                <td>{t.participant_name ?? "-"}</td>
                <td>{(t.source?.ToUpper() == "UDEMY" ? "<a href='"+ t.decision_href + "'>"+t.decision_name+"</a>" : t.decision_name ?? "-")}</td>
                <td style='text-align:right'>{priceText}</td>
                <td>{dateText}</td>
            </tr>";
            }

            htmlTable += "</table>";

            builder.HtmlBody = $@"
        <p>Dear HR Team,</p>
        <p>Please find attached the latest <b>Training Report</b> for <b>{semesterLabel}</b>.</p>
        <p>Total Trainings: <b>{trainings.Count}</b></p>
        {htmlTable}
        <p>Regards,<br/>Training System</p>
    ";
            builder.Attachments.Add(pdfPath);
            message.Body = builder.ToMessageBody();

            using (var client = new SmtpClient())
            {
                client.Connect("smtp.gmail.com", 587, MailKit.Security.SecureSocketOptions.StartTls);
                client.Authenticate("rahmatwhy00@gmail.com", "vhco tdzp avhn aqjg");
                client.Send(message);
                client.Disconnect(true);
            }

            System.IO.File.Delete(pdfPath);

            return Json(new { success = true, message = "Email sent to HR successfully!" });
        }

        public class EmailHrRequest
        {
            public int? Year { get; set; }
            public int? Semester { get; set; }
        }

        [HttpGet]
        public IActionResult GetEmailPreview(int? year, int? semester)
        {
            var connString = _configuration.GetConnectionString("PostgresConnection");
            using IDbConnection db = new NpgsqlConnection(connString);

            DateTime? semesterStart = null;
            DateTime? semesterEnd = null;

            if (year.HasValue && semester.HasValue)
            {
                if (semester == 1)
                {
                    semesterStart = new DateTime(year.Value, 1, 1);
                    semesterEnd = new DateTime(year.Value, 6, 30);
                }
                else if (semester == 2)
                {
                    semesterStart = new DateTime(year.Value, 7, 1);
                    semesterEnd = new DateTime(year.Value, 12, 31);
                }
            }

            var trainings = db.Query(@"
                SELECT
                    e.nrp,
                    e.name AS participant_name,
                    t.training_id,
                    t.title,
                    t.source,
                    t.status,
                    t.training_date,
                    CASE
                        WHEN t.source ILIKE 'UDEMY' THEN t.decision::jsonb -> 'choice' ->> 'course_name'
                        ELSE t.decision::jsonb -> 'choice' ->> 'vendor_name'
                    END AS decision_name,
                    CASE
                        WHEN t.source ILIKE 'UDEMY' THEN t.decision::jsonb -> 'choice' ->> 'price'
                        ELSE t.decision::jsonb -> 'choice' ->> 'price'
                    END AS decision_price,
                    CASE
                        WHEN t.source ILIKE 'UDEMY' THEN t.decision::jsonb -> 'choice' ->> 'link'
                        ELSE t.decision::jsonb -> 'choice' ->> 'pitch_deck'
                    END AS decision_href
                FROM public.employees e
                LEFT JOIN (
                    SELECT 
                        t.training_id,
                        t.title,
                        t.source,
                        t.status,
                        t.training_date,
                        t.decision,
                        p.obj->>'nrp' AS participant_nrp
                    FROM public.trainings t
                    LEFT JOIN LATERAL jsonb_array_elements(t.participant::jsonb) AS p(obj) ON TRUE
                    WHERE (:semesterStart IS NULL OR t.training_date >= :semesterStart)
                      AND (:semesterEnd IS NULL OR t.training_date <= :semesterEnd)
                ) t ON e.nrp = t.participant_nrp
                ORDER BY e.name ASC", new { semesterStart, semesterEnd }).ToList();

            return Json(trainings);
        }

        [HttpPost]
        public async Task<IActionResult> SaveRecommendation()
        {
            try
            {
                var form = Request.Form;
                string trainingId = form["training_id"];
                string source = form["source"].ToString().ToUpper();

                var recommendations = new List<dynamic>();
                int rowIndex = 0;

                // Iterate through all rows
                while (form.ContainsKey($"vendor_name_{rowIndex}") || form.ContainsKey($"course_name_{rowIndex}"))
                {
                    if (source == "VENDOR" && form.ContainsKey($"vendor_name_{rowIndex}"))
                    {
                        string vendorName = form[$"vendor_name_{rowIndex}"];
                        string description = form[$"description_{rowIndex}"];
                        string priceStr = form[$"price_{rowIndex}"];
                        string totalDaysStr = form[$"total_days_{rowIndex}"];

                        string pitchDeckPath = null;

                        // Check if a new file is uploaded
                        var fileKey = $"pitch_deck_{rowIndex}";
                        var file = Request.Form.Files[fileKey];
                        if (file != null && file.Length > 0)
                        {
                            string folder = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "Recommendation");
                            if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);

                            string ext = Path.GetExtension(file.FileName);
                            string safeVendorName = string.Concat(vendorName.Split(Path.GetInvalidFileNameChars()));
                            string fileName = $"{trainingId}_{safeVendorName}{ext}";
                            string fullPath = Path.Combine(folder, fileName);

                            using (var stream = new FileStream(fullPath, FileMode.Create))
                            {
                                await file.CopyToAsync(stream);
                            }

                            pitchDeckPath = $"/Recommendation/{fileName}";
                        }
                        // If no new file, use existing file path from form
                        else if (form.ContainsKey($"pitch_deck_existing_{rowIndex}"))
                        {
                            pitchDeckPath = form[$"pitch_deck_existing_{rowIndex}"];
                        }

                        recommendations.Add(new
                        {
                            vendor_name = vendorName,
                            description,
                            price = decimal.Parse(priceStr),
                            total_days = int.Parse(totalDaysStr),
                            pitch_deck = pitchDeckPath
                        });
                    }
                    else if (source == "UDEMY" && form.ContainsKey($"course_name_{rowIndex}"))
                    {
                        string courseName = form[$"course_name_{rowIndex}"];
                        string priceStr = form[$"price_{rowIndex}"];
                        string avgRatingStr = form[$"avg_rating_{rowIndex}"];
                        string totalHoursStr = form[$"total_hours_{rowIndex}"];
                        string totalRatingStr = form[$"total_rating_{rowIndex}"];
                        string link = form[$"link_{rowIndex}"];

                        recommendations.Add(new
                        {
                            course_name = courseName,
                            price = decimal.Parse(priceStr),
                            avg_rating = double.Parse(avgRatingStr),
                            total_hours = int.Parse(totalHoursStr),
                            total_rating = int.Parse(totalRatingStr),
                            link
                        });
                    }

                    rowIndex++;
                }

                // Save to database
                var connString = _configuration.GetConnectionString("PostgresConnection");
                using IDbConnection db = new NpgsqlConnection(connString);
                string sql = "UPDATE public.trainings SET recommendation = @Recommendation::jsonb WHERE training_id = @TrainingId";
                db.Execute(sql, new { Recommendation = JsonSerializer.Serialize(recommendations), TrainingId = trainingId });

                return Json(new { success = true, message = "Recommendations saved successfully!" });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpGet]
        public IActionResult GetRecommendations(string id)
        {
            try
            {
                var connString = _configuration.GetConnectionString("PostgresConnection");
                using var conn = new NpgsqlConnection(connString);
                conn.Open();

                string query = "SELECT recommendation FROM trainings WHERE training_id = @id";
                using var cmd = new NpgsqlCommand(query, conn);
                cmd.Parameters.AddWithValue("@id", id);

                var result = cmd.ExecuteScalar();

                if (result == null || result == DBNull.Value)
                {
                    return Ok(new List<object>());
                }

                var json = JsonDocument.Parse(result.ToString());
                return Ok(json.RootElement);
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public IActionResult DeleteProgress([FromBody] JsonElement model)
        {
            try
            {
                string trainingId = model.GetProperty("trainingId").GetString();
                string progressDate = model.GetProperty("progressDate").GetString();

                var connString = _configuration.GetConnectionString("PostgresConnection");
                using IDbConnection db = new NpgsqlConnection(connString);

                var progressData = db.QueryFirstOrDefault<string>(
                    "SELECT progress FROM trainings WHERE training_id = @TrainingId",
                    new { TrainingId = trainingId }
                );

                if (string.IsNullOrEmpty(progressData))
                {
                    return Json(new { success = false, message = "No progress data found." });
                }

                var progressList = JsonSerializer.Deserialize<List<Dictionary<string, object>>>(progressData);

                if (progressList == null || progressList.Count == 0)
                {
                    return Json(new { success = false, message = "Progress list is empty." });
                }

                var toDelete = progressList.FirstOrDefault(p =>
                    p.ContainsKey("progress_date") &&
                    p["progress_date"]?.ToString() == progressDate
                );

                if (toDelete != null)
                {
                    if (toDelete.ContainsKey("attachment") && toDelete["attachment"] != null)
                    {
                        string relativePath = toDelete["attachment"].ToString();
                        string fullPath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", relativePath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));

                        if (System.IO.File.Exists(fullPath))
                        {
                            System.IO.File.Delete(fullPath);
                        }
                    }

                    progressList.Remove(toDelete);
                }

                string updatedProgress = JsonSerializer.Serialize(progressList);
                string sql = "UPDATE trainings SET progress = @Progress::jsonb WHERE training_id = @TrainingId";
                db.Execute(sql, new { Progress = updatedProgress, TrainingId = trainingId });

                return Json(new { success = true, message = "Progress deleted successfully!" });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }
    }

}