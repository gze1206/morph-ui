import {createHash} from 'node:crypto';
import {execFile} from 'node:child_process';
import {verifyGh51Registration} from './phase2-benchmark.mjs';

const repo = 'repos/gze1206/morph-ui';
const sha256 = bytes => createHash('sha256').update(bytes).digest('hex');
const writers = ['OWNER', 'MEMBER', 'COLLABORATOR'];

// Reads one GitHub REST resource through the authenticated gh CLI.
export function gh51GitHubApi(path) {
  return new Promise((resolve, reject) => {
    execFile('gh', ['api', '-H', 'Accept: application/vnd.github+json', path], {maxBuffer: 16 * 1024 * 1024}, (error, stdout) => {
      if (error) { reject(new Error(`GitHub API ${path} failed: ${error.message}`)); return; }
      try { resolve(JSON.parse(stdout)); } catch { reject(new Error(`GitHub API ${path} returned invalid JSON`)); }
    });
  });
}

// GH-51 AC-14: the freeze record names a PR comment and a plan blob at a fixed commit. GitHub must confirm both:
// - the blob at that commit has exactly the plan bytes;
// - the comment belongs to the named PR, names the plan ID and plan URL, was created at the freeze time and was never edited.
// The raw API responses are returned so the run keeps GitHub's own record of the registration.
export async function authenticateGh51Registration(planBytes, freeze, start, {api = gh51GitHubApi} = {}) {
  const plan = verifyGh51Registration(planBytes, freeze, start);
  const planSha256 = sha256(planBytes);
  const planUrl = new URL(freeze.planUrl);
  const recordUrl = new URL(freeze.recordUrl);
  const filePath = planUrl.pathname.slice(`/gze1206/morph-ui/blob/${freeze.commit}/`.length);
  const pull = recordUrl.pathname.split('/').at(-1);
  const commentId = recordUrl.hash.slice('#issuecomment-'.length);

  const [comment, contents] = await Promise.all([
    api(`${repo}/issues/comments/${commentId}`),
    api(`${repo}/contents/${filePath}?ref=${freeze.commit}`),
  ]);

  if (contents?.type !== 'file' || contents.path !== filePath || contents.encoding !== 'base64' || typeof contents.content !== 'string') {
    throw new Error('Plan blob is not a base64 file at the plan path');
  }
  const blobSha256 = sha256(Buffer.from(contents.content, 'base64'));
  if (blobSha256 !== planSha256) throw new Error('Plan blob at the plan commit does not match the plan bytes');

  if (String(comment?.id) !== commentId || comment.html_url !== freeze.recordUrl ||
      comment.issue_url !== `https://api.github.com/${repo}/issues/${pull}`) throw new Error('Comment does not match the record URL');
  // Anyone can comment on a public repository; only people with write access register a plan.
  if (!writers.includes(comment.author_association)) throw new Error('Comment author is not the repository owner, a member or a collaborator');
  const body = typeof comment.body === 'string' ? comment.body : '';
  // Exactly one 64-digit hex run and exactly one plan blob link, and they are the plan's.
  const ids = body.match(/(?<![0-9a-fA-F])[0-9a-fA-F]{64,}(?![0-9a-fA-F])/g) ?? [];
  if (ids.length !== 1 || ids[0] !== freeze.planId) throw new Error('Comment does not name exactly the plan ID');
  const links = body.match(/https:\/\/github\.com\/[^\s)>\]]+\/blob\/[^\s)>\]]+/g) ?? [];
  if (links.length !== 1 || links[0] !== freeze.planUrl) throw new Error('Comment does not name exactly the plan URL');
  if (comment.created_at !== freeze.timestamp) throw new Error('Comment creation time does not match the freeze time');
  if (comment.updated_at !== comment.created_at) throw new Error('Comment was edited after registration');

  return {
    plan,
    evidence: {
      planSha256, blobSha256,
      comment: {id: comment.id, url: comment.html_url, author: comment.user?.login ?? null, authorAssociation: comment.author_association, createdAt: comment.created_at,
        updatedAt: comment.updated_at, bodySha256: sha256(body)},
      raw: {comment, contents},
    },
  };
}

// Evidence handed to a block is not trusted by any single field: authentication is replayed from the raw GitHub
// responses it carries, and the result must equal the evidence exactly.
export async function verifyGh51RegistrationEvidence(planBytes, freeze, start, evidence) {
  const raw = evidence?.raw;
  if (!raw?.comment || !raw?.contents) throw new Error('Registration evidence has no raw GitHub responses');
  const api = async path => structuredClone(path.includes('/issues/comments/') ? raw.comment : raw.contents);
  let replayed;
  try { ({evidence: replayed} = await authenticateGh51Registration(planBytes, freeze, start, {api})); }
  catch (error) { throw new Error(`Registration evidence does not authenticate: ${error.message}`); }
  if (JSON.stringify(replayed) !== JSON.stringify(evidence)) throw new Error('Registration evidence does not match its raw GitHub responses');
  return replayed;
}
