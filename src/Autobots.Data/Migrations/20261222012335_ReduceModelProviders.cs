using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Autobots.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReduceModelProviders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Rows of the removed providers that speak the OpenAI protocol become openai-compatible rows.
            migrationBuilder.Sql(
                """
                UPDATE model_connections
                SET kind = 'openai-compatible',
                    base_url = COALESCE(model_connections.base_url, old.base_url)
                FROM (VALUES
                    ('openai', 'https://api.openai.com/v1'),
                    ('openrouter', 'https://openrouter.ai/api/v1'),
                    ('google', 'https://generativelanguage.googleapis.com/v1beta/openai'),
                    ('groq', 'https://api.groq.com/openai/v1'),
                    ('xai', 'https://api.x.ai/v1'),
                    ('deepseek', 'https://api.deepseek.com'),
                    ('mistral', 'https://api.mistral.ai/v1'),
                    ('cerebras', 'https://api.cerebras.ai/v1'),
                    ('minimax', 'https://api.minimax.io/v1'),
                    ('cloudflare-workers-ai', 'https://api.cloudflare.com/client/v4/accounts/{account_id}/ai/v1'),
                    ('huggingface', 'https://router.huggingface.co/v1'),
                    ('zai', 'https://api.z.ai/api/paas/v4'),
                    ('together', 'https://api.together.xyz/v1'),
                    ('fireworks', 'https://api.fireworks.ai/inference/v1'),
                    ('ollama', 'http://localhost:11434/v1'),
                    ('vllm', 'http://localhost:8000/v1')
                ) AS old(kind, base_url)
                WHERE model_connections.kind = old.kind;
                """);

            // Bots lose the anthropic connection before the delete, so they keep existing.
            migrationBuilder.Sql(
                """
                UPDATE bots
                SET model_connection_id = NULL,
                    model_id = NULL
                WHERE model_connection_id IN (SELECT id FROM model_connections WHERE kind = 'anthropic');
                """);

            // The foreign keys delete the rows in model_role_assignments.
            migrationBuilder.Sql("DELETE FROM model_connections WHERE kind = 'anthropic';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The deleted keys and the old kinds cannot be restored, and the previous release can read openai-compatible rows.
        }
    }
}