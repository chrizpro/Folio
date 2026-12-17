# Signing

Folio adds real digital signatures: cryptographic signatures that prove who signed and show whether the
document changed afterwards. It can sign with a **CAC or PIV smart card** or with a **certificate file**
(`.pfx` / `.p12`).

![The Sign tab](/screenshots/sign.png)

## Pick a certificate

The **Sign with** box on the Sign tab lists the certificates on your computer that can sign.

- **CAC or PIV card**: insert the card, then click **Refresh**. Windows (or ActivClient, if you use it) makes
  the card's certificates available, and Folio marks them **Smart card**. Pick your signing certificate; on a
  CAC it's usually the one that isn't the email or authentication certificate.
- **Certificate file**: click **Load .pfx** and choose your `.pfx` or `.p12` file. Folio asks for its password.

Optionally fill in **Reason** (for example "I approve this document") and **Location**. Both are stored in the
signature.

## Sign

- **Place signature**: drag a box on the page where the signature should appear. A single click makes a box
  3 × 1 inches. Press **Esc** to cancel.
- **Sign invisibly**: signs without a visible block on the page.

Either way, Folio asks where to save the **signed copy** and then switches to it. With a smart card, Windows asks
for your **PIN**. The private key never leaves the card.

![A signed copy, checked in the Signatures panel](/screenshots/signed.png)

## Add a "Sign here" field for someone else

Use **Signature field** to prepare a document for another person to sign:

1. Click **Signature field** and drag a box where they should sign.
2. Optionally type who should sign (for example "Approving official"); it's shown under the line.
3. Save and send the file.

It's a standard PDF signature field, so the other person can sign it in Folio, Adobe Acrobat or another reader.

![An empty signature field waiting to be signed](/screenshots/signature-field.png)

To sign an empty field yourself, click **Sign** next to it in the **Signatures** panel, or click the box on the
page. Folio fills in that field.

## Checking signatures

Open the **Signatures** panel (left rail, or **Signatures** on the Sign tab). For each signature Folio checks:

- that the signed bytes are intact,
- whether the file was changed after signing, and
- whether the signer's certificate is trusted on this computer.

| You see | It means |
| --- | --- |
| **Valid** | Intact, unchanged and from a trusted signer. |
| **Intact · signer not trusted** | The document hasn't changed since it was signed, but this computer doesn't trust the certificate that signed it. |
| **Changed after signing** | The signed part is intact, but the file was changed after it was signed. |
| **Invalid** | The signature doesn't match the document. Don't trust it. |

::: tip CAC signatures say "signer not trusted"?
That's expected until your computer trusts the DoD root certificates. Install them with DISA's **InstallRoot**
tool, then reopen the file.
:::

## Good to know

- A signature covers the document as it was. If you change and save a signed file (notes, page edits), the
  existing signatures stop verifying. Folio warns you first.
- Signing writes a new copy, so any signatures already in that file stop verifying. There's no "sign again"
  (incremental signing) yet.
- Signatures use SHA-256 in the standard PDF format (`adbe.pkcs7.detached`), and include the intermediate
  certificates so other readers can check the chain.
- There is no timestamp server support yet.
